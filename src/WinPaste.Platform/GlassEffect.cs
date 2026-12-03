using System.Runtime.InteropServices;

namespace WinPaste.Platform;

/// <summary>
/// 毛玻璃（亚克力）背景。
///
/// 两种实现，按系统能力依次尝试：
/// 1. Win11 22H2+：DWM 系统背景材质（DWMWA_SYSTEMBACKDROP_TYPE），效果最正、开销最低；
/// 2. Win10 1803+：SetWindowCompositionAttribute 的 ACCENT_ENABLE_ACRYLICBLURBEHIND，
///    这是各路 WPF 应用通用的做法，对分层窗口也生效。
///
/// 都失败时返回 false，调用方保持纯白背景 —— 绝不允许出现「窗口变全透明看不见」。
/// </summary>
public static class GlassEffect
{
    private const int WcaAccentPolicy = 19;

    private const int AccentEnableBlurBehind = 3;
    private const int AccentEnableAcrylicBlurBehind = 4;

    private const int DwmSystemBackdropType = 38;
    private const int DwmWindowCornerPreference = 33;

    private const int BackdropTransientWindow = 3; // 亚克力
    private const int CornerRound = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public int GradientColor; // 0xAABBGGRR
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("dwmapi.dll", SetLastError = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>尝试给窗口加毛玻璃。返回是否成功，失败时调用方应保持不透明背景。</summary>
    public static bool TryEnable(IntPtr hwnd, byte alpha = 0x99)
    {
        if (hwnd == IntPtr.Zero) return false;

        var round = CornerRound;
        DwmSetWindowAttribute(hwnd, DwmWindowCornerPreference, ref round, sizeof(int));

        // 顺序很关键：本窗口是分层窗口（AllowsTransparency=True），
        // DWM 的系统背景材质对分层窗口不生效，即使返回成功也可能是空操作，
        // 所以先走 Accent 策略 —— 它是唯一对分层窗口真正有效的路子。
        if (TryAccent(hwnd, AccentEnableAcrylicBlurBehind, alpha)) return true;
        if (TryAccent(hwnd, AccentEnableBlurBehind, alpha)) return true;

        var backdrop = BackdropTransientWindow;
        return DwmSetWindowAttribute(hwnd, DwmSystemBackdropType, ref backdrop, sizeof(int)) == 0;
    }

    private static bool TryAccent(IntPtr hwnd, int state, byte alpha)
    {
        // GradientColor 是 ABGR 排列，这里给一层极浅的暖白，别压住文字对比度
        var policy = new AccentPolicy
        {
            AccentState = state,
            AccentFlags = 2,
            GradientColor = (alpha << 24) | (0xFA << 16) | (0xF7 << 8) | 0xF5
        };

        var size = Marshal.SizeOf<AccentPolicy>();
        var buffer = Marshal.AllocHGlobal(size);

        try
        {
            Marshal.StructureToPtr(policy, buffer, false);

            var data = new WindowCompositionAttributeData
            {
                Attribute = WcaAccentPolicy,
                Data = buffer,
                SizeOfData = size
            };

            return SetWindowCompositionAttribute(hwnd, ref data) != 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
