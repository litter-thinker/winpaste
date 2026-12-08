using System.IO;
using WinPaste.Core;
using WinPaste.Data;
using WinPaste.Platform;

namespace WinPaste.App;

/// <summary>
/// 收录管道：剪贴板变化 → 隐私检查 → 去重入库 → LRU 淘汰 → 通知界面。
/// 读剪贴板一律在后台线程，绝不阻塞 UI；同一时刻只处理一次，避免连续复制时抖动。
/// </summary>
public sealed class ClipService : IDisposable
{
    /// <summary>非收藏条目的总数上限，超出按最久未用淘汰。</summary>
    public const int MaxItems = 500;

    /// <summary>其中图片单独再设一个上限，保证图片不会被文字挤光。</summary>
    public const int MaxImages = 200;

    /// <summary>单条文本上限。Paste 之类工具也在几十万字符量级，这里取 20 万。</summary>
    public const int MaxTextChars = 200_000;

    /// <summary>图片总体积上限。条数控制挡不住 4K 截图，这里再加一道体积闸。</summary>
    public const long MaxImageBytes = 800L * 1024 * 1024;

    private readonly ClipStore _store;
    private readonly object _writeGate = new();
    private readonly HashSet<long> _hidden = new();

    private int _busy;
    private long _suppressUntil;
    private IReadOnlyList<ClipRecord> _cache = Array.Empty<ClipRecord>();

    /// <summary>列表内容变了。可能在任意线程触发，订阅方需自行切回 UI 线程。</summary>
    public event Action? Changed;

    public ClipService(string dbPath)
    {
        _store = new ClipStore(dbPath);
        _cache = _store.All();
    }

    public IReadOnlyList<ClipRecord> Snapshot()
        => _hidden.Count == 0 ? _cache : _cache.Where(c => !_hidden.Contains(c.Id)).ToList();

    /// <summary>删除的「软」阶段：只从列表里藏起来，数据库还在，可以撤销。</summary>
    public void Hide(long id) => _hidden.Add(id);

    public void Unhide(long id)
    {
        _hidden.Remove(id);
        Changed?.Invoke();
    }

    /// <summary>撤销窗口过了，真正落库删除。</summary>
    public void CommitDelete(long id)
    {
        _hidden.Remove(id);

        lock (_writeGate)
        {
            var removed = _store.Delete(id);
            ImageStore.DeleteFiles(removed.Full, removed.Thumb);
            _cache = _store.All();
        }

        Changed?.Invoke();
    }

    /// <summary>暂停时不收录，但已有内容仍可查看和复制。</summary>
    public bool Paused { get; set; }

    /// <summary>我们刚往剪贴板里写过东西时调用，避免把自己的写入再收录一遍。</summary>
    public void SuppressSelfWrite(int milliseconds = 500)
        => Interlocked.Exchange(ref _suppressUntil, Environment.TickCount64 + milliseconds);

    /// <summary>收到 WM_CLIPBOARDUPDATE 时调用。立即返回，实际处理在后台。</summary>
    public void OnClipboardChanged()
    {
        if (Paused) return;
        if (Environment.TickCount64 < Interlocked.Read(ref _suppressUntil)) return;
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (PrivacyFilter.IsExcluded()) return;

                // 图片优先：浏览器复制图片时通常同时带一份文字（图片地址），
                // 先判图能避免把 URL 当成内容存进去。
                var changed = TryCaptureImage() || TryCaptureText();
                if (!changed) return;

                lock (_writeGate)
                {
                    foreach (var removed in _store.EnforceLimit(MaxItems, MaxImages))
                        ImageStore.DeleteFiles(removed.Full, removed.Thumb);

                    _cache = _store.All();
                    EnforceImageBudget();
                }

                Log.Info($"已收录，当前 {_cache.Count} 条");
                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error("收录剪贴板失败", ex);
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        });
    }

    /// <summary>剪贴板里有图片就收图。读剪贴板必须在 UI（STA）线程，故用 Dispatcher 转一次。</summary>
    private bool TryCaptureImage()
    {
        try
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null) return false;

            var source = dispatcher.Invoke(ImageStore.TryReadClipboard);
            if (source is null) return false;

            var saved = ImageStore.Save(source);
            if (saved is null) return false;

            lock (_writeGate)
            {
                return _store.AddImage(
                    saved.Value.Hash, saved.Value.Full, saved.Value.Thumb,
                    saved.Value.Width, saved.Value.Height);
            }
        }
        catch (Exception ex)
        {
            Log.Error("收录图片失败", ex);
            return false;
        }
    }

    private bool TryCaptureText()
    {
        if (!ClipboardIo.TryReadText(out var text)) return false;
        if (string.IsNullOrWhiteSpace(text)) return false;

        // 超长文本截断，避免一条几 MB 的日志把库和界面拖垮
        if (text.Length > MaxTextChars)
        {
            Log.Info($"文本超长已截断: {text.Length} → {MaxTextChars} 字");
            text = text[..MaxTextChars];
        }

        lock (_writeGate)
        {
            return _store.UpsertText(text);
        }
    }

    /// <summary>图片总体积超限时，从最久未用的开始删，直到回到预算内。收藏项不参与。</summary>
    private void EnforceImageBudget()
    {
        var images = _cache
            .Where(c => c.Kind == "image" && !c.Pinned)
            .OrderBy(c => c.UsedAt)
            .ToList();

        if (images.Count == 0) return;

        long total = 0;
        foreach (var image in images) total += FileSize(image.ImagePath);

        if (total <= MaxImageBytes) return;

        var freed = 0L;

        foreach (var image in images)
        {
            if (total - freed <= MaxImageBytes) break;

            var size = FileSize(image.ImagePath);
            var removed = _store.Delete(image.Id);
            ImageStore.DeleteFiles(removed.Full, removed.Thumb);
            freed += size;
        }

        Log.Info($"图片体积超限，已清理 {freed / 1024 / 1024} MB");
        _cache = _store.All();
    }

    private static long FileSize(string? path)
    {
        try
        {
            return string.IsNullOrEmpty(path) ? 0 : new FileInfo(path).Length;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>把某条写回剪贴板，并抑制自我收录。</summary>
    public bool CopyToClipboard(ClipRecord clip)
    {
        if (clip.Kind == "image")
            return CopyImageToClipboard(clip);

        var text = clip.Content;
        if (string.IsNullOrEmpty(text)) return false;

        SuppressSelfWrite();
        if (!ClipboardIo.SetText(text))
        {
            Log.Error("写剪贴板失败");
            return false;
        }

        lock (_writeGate)
        {
            _store.Touched(clip.Id);
            _cache = _store.All();
        }

        return true;
    }

    private bool CopyImageToClipboard(ClipRecord clip)
    {
        var bitmap = ImageStore.Load(clip.ImagePath);
        if (bitmap is null)
        {
            Log.Error($"图片文件缺失: {clip.ImagePath}");
            return false;
        }

        try
        {
            SuppressSelfWrite();
            System.Windows.Application.Current?.Dispatcher.Invoke(
                () => System.Windows.Clipboard.SetImage(bitmap));
        }
        catch (Exception ex)
        {
            Log.Error("写剪贴板图片失败", ex);
            return false;
        }

        lock (_writeGate)
        {
            _store.Touched(clip.Id);
            _cache = _store.All();
        }

        return true;
    }

    /// <summary>手写便签：直接入库并固定，不参与 LRU 淘汰。</summary>
    public void AddNote(string text)
    {
        lock (_writeGate)
        {
            if (_store.AddNote(text) == 0) return;
            _cache = _store.All();
        }

        Changed?.Invoke();
    }

    /// <summary>预览里改过内容后写回。</summary>
    public void UpdateText(long id, string text)
    {
        lock (_writeGate)
        {
            _store.UpdateText(id, text);
            _cache = _store.All();
        }

        Changed?.Invoke();
    }

    public void TogglePin(ClipRecord clip)    {
        lock (_writeGate)
        {
            _store.SetPinned(clip.Id, !clip.Pinned);
            _cache = _store.All();
        }

        Changed?.Invoke();
    }

    public void Delete(ClipRecord clip)
    {
        lock (_writeGate)
        {
            _store.Delete(clip.Id);
            _cache = _store.All();
        }

        Changed?.Invoke();
    }

    public void Dispose() => _store.Dispose();
}
