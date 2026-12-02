using System.Runtime.InteropServices;

namespace WinPaste.Platform;

/// <summary>
/// 全局键盘钩子，只为一件事：识别「单按一下 Alt」和「Alt + 数字」。
///
/// 面板默认不抢焦点，普通按键到不了它，只能从系统层面看。
/// 注意：钩子看到的是所有按键，所以必须判断「Alt 按下期间有没有按过别的键」，
/// 否则 Alt+V 这种热键会被误判成「单按 Alt」。
/// </summary>
public sealed class KeyboardWatcher : IDisposable
{
    private readonly NativeMethods.LowLevelKeyboardProc _proc;
    private IntPtr _hook;

    private bool _altDown;
    private bool _otherKeyWhileAlt;

    /// <summary>单按了一下 Alt（按下期间没碰其他键）。</summary>
    public event Action? AltTapped;

    /// <summary>Alt + 数字。返回 true 表示已消费，该按键不再传给前台程序。</summary>
    public event Func<int, bool>? AltDigit;

    public KeyboardWatcher()
    {
        _proc = Callback;
        _hook = NativeMethods.SetWindowsHookExKeyboard(
            NativeMethods.WH_KEYBOARD_LL,
            _proc,
            NativeMethods.GetModuleHandle(null),
            0);
    }

    public bool IsActive => _hook != IntPtr.Zero;

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                var vk = (int)info.vkCode;

                if (wParam == (IntPtr)NativeMethods.WM_SYSKEYDOWN)
                {
                    if (IsAltKey(vk))
                    {
                        _altDown = true;
                        _otherKeyWhileAlt = false;
                    }
                    else
                    {
                        _otherKeyWhileAlt = true;

                        if (_altDown && TryMapDigit(vk, out var index))
                        {
                            var consumed = AltDigit?.Invoke(index) ?? false;
                            if (consumed) return (IntPtr)1;
                        }
                    }
                }
                else if (wParam == (IntPtr)NativeMethods.WM_KEYDOWN)
                {
                    // Alt 按着时普通字符键也会走 SYSKEYDOWN，这里主要兜住极少数情况
                    if (_altDown) _otherKeyWhileAlt = true;
                }
                else if ((wParam == (IntPtr)NativeMethods.WM_SYSKEYUP || wParam == (IntPtr)NativeMethods.WM_KEYUP)
                         && IsAltKey(vk))
                {
                    var wasTap = _altDown && !_otherKeyWhileAlt;
                    _altDown = false;
                    _otherKeyWhileAlt = false;

                    if (wasTap) AltTapped?.Invoke();
                }
            }
        }
        catch
        {
            // 钩子回调里抛异常会被系统摘掉钩子，必须吞
        }

        return NativeMethods.CallNextHookExKeyboard(_hook, nCode, wParam, lParam);
    }

    /// <summary>左 Alt / 右 Alt / 通用 Alt 都算。</summary>
    private static bool IsAltKey(int vk) => vk is 0x12 or 0xA4 or 0xA5;

    /// <summary>1–9 → 0–8；0 视作第 10 张。</summary>
    private static bool TryMapDigit(int vk, out int index)
    {
        if (vk >= 0x31 && vk <= 0x39) // '1'..'9'
        {
            index = vk - 0x31;
            return true;
        }

        if (vk == 0x30) // '0'
        {
            index = 9;
            return true;
        }

        index = -1;
        return false;
    }

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        NativeMethods.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }
}
