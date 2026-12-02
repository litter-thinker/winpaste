namespace WinPaste.Platform;

/// <summary>
/// 全局热键。注册失败要能被界面层读到（不能静默失败，否则用户按了没反应会直接卸载）。
/// </summary>
public sealed class HotkeyManager
{
    public const int DefaultId = 0x5750;

    private readonly IntPtr _hwnd;
    private readonly int _id;
    private bool _registered;

    public HotkeyManager(IntPtr hwnd, int id = DefaultId)
    {
        _hwnd = hwnd;
        _id = id;
    }

    public bool IsRegistered => _registered;

    /// <summary>Ctrl + Shift + V</summary>
    public bool RegisterDefault()
        => Register(NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_NOREPEAT, 0x56 /* V */);

    public bool Register(uint modifiers, uint virtualKey)
    {
        Unregister();
        _registered = NativeMethods.RegisterHotKey(_hwnd, _id, modifiers, virtualKey);
        return _registered;
    }

    public void Unregister()
    {
        if (!_registered) return;
        NativeMethods.UnregisterHotKey(_hwnd, _id);
        _registered = false;
    }
}
