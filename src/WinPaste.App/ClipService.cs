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
    public const int MaxTextItems = 50;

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
            _store.Delete(id);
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
                if (!ClipboardIo.TryReadText(out var text)) return;
                if (string.IsNullOrWhiteSpace(text)) return;

                lock (_writeGate)
                {
                    if (!_store.UpsertText(text)) return;
                    _store.EnforceTextLimit(MaxTextItems);
                    _cache = _store.All();
                }

                Log.Info($"收录 {text.Length} 字，当前 {_cache.Count} 条");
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

    /// <summary>把某条写回剪贴板，并抑制自我收录。</summary>
    public bool CopyToClipboard(ClipRecord clip)
    {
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
