using System.Runtime.InteropServices;

namespace WinPaste.Platform;

/// <summary>
/// 全局左键点击监听。面板不抢焦点时，就收不到 Deactivated，
/// 只能靠这个判断「用户点了面板外面」，从而自动收起。
/// 回调在 UI 线程执行（钩子装在带消息循环的线程上），可以直接改界面状态。
/// </summary>
public sealed class MouseClickWatcher : IDisposable
{
    private readonly NativeMethods.LowLevelMouseProc _proc;
    private IntPtr _hook;

    public event Action<int, int>? LeftButtonDown;

    public MouseClickWatcher()
    {
        _proc = Callback;
        _hook = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_MOUSE_LL,
            _proc,
            NativeMethods.GetModuleHandle(null),
            0);
    }

    public bool IsActive => _hook != IntPtr.Zero;

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_LBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                LeftButtonDown?.Invoke(info.pt.X, info.pt.Y);
            }
        }
        catch
        {
            // 钩子回调里绝不能抛，否则钩子会被系统摘掉
        }

        return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        NativeMethods.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }
}
