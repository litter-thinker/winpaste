namespace WinPaste.Platform;

/// <summary>一个可选的全局快捷键。</summary>
public sealed record HotkeyPreset(string Id, string Display, uint Modifiers, uint VirtualKey);

/// <summary>
/// 快捷键候选。默认 `Alt + V`：一个修饰键 + 一个字母，左手单手可完成，且 V 对应「粘贴」语义。
/// 不提供「裸按键」选项——那会把该按键从所有程序手里抢走，打字都会触发。
/// </summary>
public static class HotkeyPresets
{
    private const uint Alt = NativeMethods.MOD_ALT;
    private const uint Ctrl = NativeMethods.MOD_CONTROL;
    private const uint Shift = NativeMethods.MOD_SHIFT;

    private const uint Vk_V = 0x56;
    private const uint Vk_Oem3 = 0xC0; // 反引号 / ~

    public static IReadOnlyList<HotkeyPreset> All { get; } = new[]
    {
        new HotkeyPreset("alt_v", "Alt + V", Alt, Vk_V),
        new HotkeyPreset("alt_grave", "Alt + `", Alt, Vk_Oem3),
        new HotkeyPreset("ctrl_grave", "Ctrl + `", Ctrl, Vk_Oem3),
        new HotkeyPreset("ctrl_shift_v", "Ctrl + Shift + V", Ctrl | Shift, Vk_V)
    };

    public static HotkeyPreset Default => All[0];

    public static HotkeyPreset Get(string? id)
        => All.FirstOrDefault(p => p.Id == id) ?? Default;
}
