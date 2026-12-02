namespace WinPaste.Data;

/// <summary>一条剪贴板记录。字段与 docs/03-数据模型.md 的 clips 表一一对应。</summary>
public sealed class ClipRecord
{
    public long Id { get; set; }
    public string Kind { get; set; } = "text";
    public string? Content { get; set; }
    public string? ImagePath { get; set; }
    public string? ThumbPath { get; set; }
    public string Hash { get; set; } = "";
    public bool Pinned { get; set; }
    public long CreatedAt { get; set; }
    public long UsedAt { get; set; }
    public int HitCount { get; set; } = 1;
    public int CharCount { get; set; }
    public string? SourceApp { get; set; }

    public string Preview => Content ?? "";
}
