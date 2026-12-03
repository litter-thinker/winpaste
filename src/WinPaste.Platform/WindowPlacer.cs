namespace WinPaste.Platform;

/// <summary>
/// 计算面板应该出现在哪里：跟随当前焦点窗口，空间不足则翻到上方，并裁剪到显示器工作区内。
/// 输入输出均为物理像素。
/// </summary>
public static class WindowPlacer
{
    private const int Gap = 8;

    /// <summary>
    /// 底部停靠：贴住鼠标所在显示器的屏幕底部，左右和底部各留一点空隙，
    /// 让它看起来是一块浮起来的圆角板子，而不是一条贴死屏幕边的色带。
    /// 返回物理像素。
    /// </summary>
    public static (int X, int Y, int Width, int Height) BottomDock(int heightPercent = 25, int sideMargin = 16, int bottomGap = 12)
    {
        var cursor = new POINT();
        var hasCursor = NativeMethods.GetCursorPos(out cursor);

        var monitor = hasCursor
            ? NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST)
            : NativeMethods.MonitorFromPoint(new POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY);

        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
            return (0, 800, 1280, 240);

        var work = info.rcWork;

        var targetHeight = Math.Max(200, work.Height * heightPercent / 100);
        var height = targetHeight - bottomGap;
        var width = Math.Max(320, work.Width - sideMargin * 2);

        return (work.Left + sideMargin, work.Bottom - bottomGap - height, width, height);
    }

    public static (int X, int Y) Place(RECT self)
    {
        var fg = NativeMethods.GetForegroundWindow();

        if (fg == IntPtr.Zero ||
            !NativeMethods.GetWindowRect(fg, out var target) ||
            target.Width <= 0 || target.Height <= 0)
        {
            return CenterOf(NativeMethods.MonitorFromPoint(new POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY), self);
        }

        var monitor = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };

        if (!NativeMethods.GetMonitorInfo(monitor, ref info))
            return CenterOf(NativeMethods.MonitorFromPoint(new POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY), self);

        var work = info.rcWork;

        var x = target.Left + (target.Width - self.Width) / 2;
        var y = target.Bottom + Gap;
        if (y + self.Height > work.Bottom)
            y = target.Top - self.Height - Gap;

        var maxX = Math.Max(work.Left + Gap, work.Right - self.Width - Gap);
        var maxY = Math.Max(work.Top + Gap, work.Bottom - self.Height - Gap);

        x = Math.Clamp(x, work.Left + Gap, maxX);
        y = Math.Clamp(y, work.Top + Gap, maxY);

        return (x, y);
    }

    private static (int X, int Y) CenterOf(IntPtr monitor, RECT self)
    {
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
            return (100, 100);

        var work = info.rcWork;
        return (work.Left + (work.Width - self.Width) / 2, work.Top + (work.Height - self.Height) / 2);
    }
}
