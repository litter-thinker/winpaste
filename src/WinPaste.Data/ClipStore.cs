using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace WinPaste.Data;

/// <summary>
/// clips 表的读写。单连接长持有，桌面单进程场景足够。
/// 所有方法都是同步的，调用方负责放到后台线程。
/// </summary>
public sealed class ClipStore : IDisposable
{
    private readonly SqliteConnection _conn;

    public ClipStore(string dbPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

        _conn = new SqliteConnection($"Data Source={dbPath}");
        _conn.Open();

        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA synchronous=NORMAL;");
        InitSchema();
    }

    private void InitSchema()
    {
        Exec("""
             CREATE TABLE IF NOT EXISTS clips (
                 id          INTEGER PRIMARY KEY AUTOINCREMENT,
                 kind        TEXT    NOT NULL CHECK (kind IN ('text','image')),
                 content     TEXT,
                 image_path  TEXT,
                 thumb_path  TEXT,
                 hash        TEXT    NOT NULL,
                 pinned      INTEGER NOT NULL DEFAULT 0,
                 created_at  INTEGER NOT NULL,
                 used_at     INTEGER NOT NULL,
                 hit_count   INTEGER NOT NULL DEFAULT 1,
                 char_count  INTEGER NOT NULL DEFAULT 0,
                 source_app  TEXT
             );
             """);

        Exec("CREATE UNIQUE INDEX IF NOT EXISTS ux_clips_hash ON clips(hash);");
        Exec("CREATE INDEX IF NOT EXISTS ix_clips_order ON clips(pinned DESC, used_at DESC);");

        MigrateToV2();
    }

    /// <summary>
    /// v2：为将来的多设备同步预留字段。
    /// uid 全局唯一（跨设备不撞车）、updated_at 用于冲突合并、
    /// deleted_at 做软删除（同步需要墓碑，否则删掉的条目会被另一台设备"复活"）。
    /// </summary>
    private void MigrateToV2()
    {
        // 不能只看 user_version：老版本每次启动都会把它重置为 1，
        // 可能出现「版本号是 1、列却已经存在」的状态，直接 ALTER 会崩。
        // 所以按列是否存在逐个判断，保证幂等。
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = _conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(clips);";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) columns.Add(reader.GetString(1));
        }

        if (!columns.Contains("uid"))
            Exec("ALTER TABLE clips ADD COLUMN uid TEXT;");

        if (!columns.Contains("updated_at"))
            Exec("ALTER TABLE clips ADD COLUMN updated_at INTEGER;");

        if (!columns.Contains("deleted_at"))
            Exec("ALTER TABLE clips ADD COLUMN deleted_at INTEGER;");

        Exec("UPDATE clips SET uid = lower(hex(randomblob(16))) WHERE uid IS NULL;");
        Exec("UPDATE clips SET updated_at = used_at WHERE updated_at IS NULL;");

        Exec("CREATE UNIQUE INDEX IF NOT EXISTS ux_clips_uid ON clips(uid);");
        Exec("PRAGMA user_version = 2;");
    }

    private object? ScalarRaw(string sql)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    /// <summary>
    /// 规范化 → 哈希 → 命中则只更新时间，未命中则插入。
    /// 返回 true 表示列表内容真的变了（需要刷新界面）。
    /// </summary>
    public bool UpsertText(string raw, string? sourceApp = null)
    {
        var text = Normalize(raw);
        if (text.Length == 0) return false;

        var hash = Hash(text);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        using var find = _conn.CreateCommand();
        find.CommandText = "SELECT id FROM clips WHERE hash = $h LIMIT 1;";
        find.Parameters.AddWithValue("$h", hash);
        var existing = find.ExecuteScalar();

        if (existing is not null and not DBNull)
        {
            using var bump = _conn.CreateCommand();
            bump.CommandText = """
                               UPDATE clips
                               SET used_at = $now, hit_count = hit_count + 1
                               WHERE hash = $h;
                               """;
            bump.Parameters.AddWithValue("$now", now);
            bump.Parameters.AddWithValue("$h", hash);
            bump.ExecuteNonQuery();
            return true;
        }

        using var insert = _conn.CreateCommand();
        insert.CommandText = """
                             INSERT INTO clips (kind, content, hash, pinned, created_at, used_at, hit_count, char_count, source_app, uid, updated_at)
                             VALUES ('text', $c, $h, 0, $now, $now, 1, $len, $src, lower(hex(randomblob(16))), $now);
                             """;
        insert.Parameters.AddWithValue("$c", text);
        insert.Parameters.AddWithValue("$h", hash);
        insert.Parameters.AddWithValue("$now", now);
        insert.Parameters.AddWithValue("$len", text.Length);
        insert.Parameters.AddWithValue("$src", (object?)sourceApp ?? DBNull.Value);
        insert.ExecuteNonQuery();
        return true;
    }

    public List<ClipRecord> All()
    {
        var list = new List<ClipRecord>();

        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
                          SELECT id, kind, content, image_path, thumb_path, hash, pinned,
                                 created_at, used_at, hit_count, char_count, source_app
                          FROM clips
                          ORDER BY pinned DESC, used_at DESC;
                          """;

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ClipRecord
            {
                Id = r.GetInt64(0),
                Kind = r.GetString(1),
                Content = r.IsDBNull(2) ? null : r.GetString(2),
                ImagePath = r.IsDBNull(3) ? null : r.GetString(3),
                ThumbPath = r.IsDBNull(4) ? null : r.GetString(4),
                Hash = r.GetString(5),
                Pinned = r.GetInt32(6) != 0,
                CreatedAt = r.GetInt64(7),
                UsedAt = r.GetInt64(8),
                HitCount = r.GetInt32(9),
                CharCount = r.GetInt32(10),
                SourceApp = r.IsDBNull(11) ? null : r.GetString(11)
            });
        }

        return list;
    }

    /// <summary>手动写入一条便签，默认即为固定状态（不会被淘汰）。</summary>
    public long AddNote(string raw)
    {
        var text = Normalize(raw);
        if (text.Length == 0) return 0;

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // 内容已存在：直接置为固定并置顶，不重复插入
        using var find = _conn.CreateCommand();
        find.CommandText = "SELECT id FROM clips WHERE hash = $h LIMIT 1;";
        find.Parameters.AddWithValue("$h", Hash(text));
        var existing = find.ExecuteScalar();

        if (existing is not null and not DBNull)
        {
            var id = Convert.ToInt64(existing);
            using var bump = _conn.CreateCommand();
            bump.CommandText = "UPDATE clips SET pinned = 1, used_at = $now WHERE id = $id;";
            bump.Parameters.AddWithValue("$now", now);
            bump.Parameters.AddWithValue("$id", id);
            bump.ExecuteNonQuery();
            return id;
        }

        using var insert = _conn.CreateCommand();
        insert.CommandText = """
                             INSERT INTO clips (kind, content, hash, pinned, created_at, used_at, hit_count, char_count, source_app, uid, updated_at)
                             VALUES ('text', $c, $h, 1, $now, $now, 1, $len, NULL, lower(hex(randomblob(16))), $now);
                             SELECT last_insert_rowid();
                             """;
        insert.Parameters.AddWithValue("$c", text);
        insert.Parameters.AddWithValue("$h", Hash(text));
        insert.Parameters.AddWithValue("$now", now);
        insert.Parameters.AddWithValue("$len", text.Length);
        return Convert.ToInt64(insert.ExecuteScalar());
    }

    /// <summary>插入一条图片记录。已存在同哈希时只更新时间。</summary>
    public bool AddImage(string hash, string fullPath, string thumbPath, int width, int height)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        using var find = _conn.CreateCommand();
        find.CommandText = "SELECT id FROM clips WHERE hash = $h LIMIT 1;";
        find.Parameters.AddWithValue("$h", hash);
        var existing = find.ExecuteScalar();

        if (existing is not null and not DBNull)
        {
            using var bump = _conn.CreateCommand();
            bump.CommandText = "UPDATE clips SET used_at = $now, updated_at = $now, hit_count = hit_count + 1 WHERE hash = $h;";
            bump.Parameters.AddWithValue("$now", now);
            bump.Parameters.AddWithValue("$h", hash);
            bump.ExecuteNonQuery();
            return false;
        }

        using var insert = _conn.CreateCommand();
        insert.CommandText = """
                             INSERT INTO clips (kind, content, image_path, thumb_path, hash, pinned, created_at, used_at, hit_count, char_count, uid, updated_at)
                             VALUES ('image', $dims, $full, $thumb, $h, 0, $now, $now, 1, 0, lower(hex(randomblob(16))), $now);
                             """;
        insert.Parameters.AddWithValue("$dims", $"{width}×{height}");
        insert.Parameters.AddWithValue("$full", fullPath);
        insert.Parameters.AddWithValue("$thumb", thumbPath);
        insert.Parameters.AddWithValue("$h", hash);
        insert.Parameters.AddWithValue("$now", now);
        insert.ExecuteNonQuery();
        return true;
    }

    public void SetPinned(long id, bool pinned)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET pinned = $p WHERE id = $id;";
        cmd.Parameters.AddWithValue("$p", pinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 预览里改过内容后写回。哈希要重算，否则去重会失效。
    /// 若新内容与另一条撞哈希，退化为只改内容不动哈希，避免整次保存失败。
    /// </summary>
    public void UpdateText(long id, string raw)
    {
        var text = Normalize(raw);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                              UPDATE clips
                              SET content = $c, hash = $h, char_count = $len, used_at = $now, updated_at = $now
                              WHERE id = $id;
                              """;
            cmd.Parameters.AddWithValue("$c", text);
            cmd.Parameters.AddWithValue("$h", Hash(text));
            cmd.Parameters.AddWithValue("$len", text.Length);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                              UPDATE clips
                              SET content = $c, char_count = $len, used_at = $now, updated_at = $now
                              WHERE id = $id;
                              """;
            cmd.Parameters.AddWithValue("$c", text);
            cmd.Parameters.AddWithValue("$len", text.Length);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>更新最后使用时间，命中计数 +1。</summary>
    public void Touched(long id)    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET used_at = $now, hit_count = hit_count + 1 WHERE id = $id;";
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>删除一条记录，返回它的图片路径，便于调用方清理磁盘文件。</summary>
    public (string? Full, string? Thumb) Delete(long id)
    {
        string? full = null;
        string? thumb = null;

        using (var sel = _conn.CreateCommand())
        {
            sel.CommandText = "SELECT image_path, thumb_path FROM clips WHERE id = $id;";
            sel.Parameters.AddWithValue("$id", id);
            using var r = sel.ExecuteReader();
            if (r.Read())
            {
                full = r.IsDBNull(0) ? null : r.GetString(0);
                thumb = r.IsDBNull(1) ? null : r.GetString(1);
            }
        }

        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "DELETE FROM clips WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();

        return (full, thumb);
    }

    /// <summary>
    /// LRU 淘汰：先按图片数量上限淘汰最旧的图片，再按总条数上限淘汰。
    /// 收藏项永不参与。返回被删掉的图片路径，交给调用方删文件。
    /// </summary>
    public List<(string? Full, string? Thumb)> EnforceLimit(int totalLimit, int imageLimit)
    {
        var removed = new List<(string?, string?)>();

        var imageCount = ScalarCount("pinned = 0 AND kind = 'image'");
        if (imageCount > imageLimit)
            removed.AddRange(DeleteOldest("pinned = 0 AND kind = 'image'", imageCount - imageLimit));

        var total = ScalarCount("pinned = 0");
        if (total > totalLimit)
            removed.AddRange(DeleteOldest("pinned = 0", total - totalLimit));

        return removed;
    }

    private int ScalarCount(string where)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM clips WHERE {where};";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private List<(string? Full, string? Thumb)> DeleteOldest(string where, int count)
    {
        var removed = new List<(string?, string?)>();
        if (count <= 0) return removed;

        var ids = new List<long>();

        using (var sel = _conn.CreateCommand())
        {
            sel.CommandText = $"""
                               SELECT id, image_path, thumb_path FROM clips
                               WHERE {where}
                               ORDER BY used_at ASC
                               LIMIT $n;
                               """;
            sel.Parameters.AddWithValue("$n", count);

            using var r = sel.ExecuteReader();
            while (r.Read())
            {
                ids.Add(r.GetInt64(0));
                removed.Add((r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
            }
        }

        foreach (var id in ids)
        {
            using var del = _conn.CreateCommand();
            del.CommandText = "DELETE FROM clips WHERE id = $id;";
            del.Parameters.AddWithValue("$id", id);
            del.ExecuteNonQuery();
        }

        return removed;
    }

    public static string Normalize(string raw)
        => raw.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    public static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes.AsSpan(0, 16)).ToLowerInvariant();
    }

    private void Exec(string sql)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _conn.Dispose();
}
