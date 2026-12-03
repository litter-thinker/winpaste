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

    /// <summary>Alt 被按住（数字应立刻显示出来）。</summary>
    public event Action? AltPressed;

    /// <summary>Alt 松开（数字消失）。</summary>
    public event Action? AltReleased;

    /// <summary>按住 Alt 期间按了别的键（如 Tab），数字先撤掉，避免碍眼。</summary>
    public event Action? AltOtherKey;

    /// <summary>Alt + 数字。返回 true 表示已消费，该按键不再传给前台程序。</summary>
    public event Func<int, bool>? AltDigit;

    /// <summary>Alt + D：切到收藏夹。返回 true 表示已消费。</summary>
    public event Func<bool>? AltD;

    /// <summary>Alt + F：进入搜索。返回 true 表示已消费。</summary>
    public event Func<bool>? AltF;

    /// <summary>
    /// 无修饰键的方向键 / 回车。参数: 0=左 1=右 2=Home 3=End 4=Enter。
    /// 返回 true 表示已消费。
    /// </summary>
    public event Func<int, bool>? NavKey;

    private const int NavLeft = 0, NavRight = 1, NavHome = 2, NavEnd = 3, NavEnter = 4, NavSpace = 5;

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

                if (wParam == (IntPtr)NativeMethods.WM_SYSKEYDOWN || wParam == (IntPtr)NativeMethods.WM_KEYDOWN)
                {
                    if (IsAltKey(vk))
                    {
                        if (!_altDown)
                        {
                            _altDown = true;
                            AltPressed?.Invoke();
                        }
                    }
                    else if (IsAltPhysicallyDown())
                    {
                        // 不能只信事件里记的 _altDown：Alt 按下后系统可能先甩一个抬起消息
                        // （菜单模式），状态会被清掉，数字就按不动了。直接查物理键盘。
                        switch (vk)
                        {
                            case 0x44: // D
                                if (AltD?.Invoke() ?? false) return (IntPtr)1;
                                break;
                            case 0x46: // F
                                if (AltF?.Invoke() ?? false) return (IntPtr)1;
                                break;
                            default:
                                if (TryMapDigit(vk, out var index))
                                {
                                    if (AltDigit?.Invoke(index) ?? false) return (IntPtr)1;
                                }
                                else
                                {
                                    AltOtherKey?.Invoke();
                                }
                                break;
                        }
                    }
                    else
                    {
                        // 裸方向键 / 回车：面板可见时用来移动选中、确认粘贴
                        if (!IsCtrlPhysicallyDown())
                        {
                            var nav = MapNavKey(vk);
                            if (nav >= 0 && (NavKey?.Invoke(nav) ?? false)) return (IntPtr)1;
                        }
                    }
                }
                else if ((wParam == (IntPtr)NativeMethods.WM_SYSKEYUP || wParam == (IntPtr)NativeMethods.WM_KEYUP)
                         && IsAltKey(vk))
                {
                    _altDown = false;
                    AltReleased?.Invoke();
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

    /// <summary>直接问系统：此刻 Alt 键在物理上是否按着。比记事件状态可靠得多。</summary>
    public static bool IsAltPhysicallyDown()
        => (NativeMethods.GetAsyncKeyState((int)NativeMethods.VK_MENU) & 0x8000) != 0;

    private static bool IsCtrlPhysicallyDown()
        => (NativeMethods.GetAsyncKeyState(0x11) & 0x8000) != 0;

    private static int MapNavKey(int vk) => vk switch
    {
        0x25 => NavLeft,
        0x27 => NavRight,
        0x24 => NavHome,
        0x23 => NavEnd,
        0x0D => NavEnter,
        0x20 => NavSpace,
        _ => -1
    };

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
