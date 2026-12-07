using System.Reflection;

namespace WinPaste.App;

/// <summary>版本与产品信息，统一从这里取，避免各处硬编码。</summary>
internal static class AppInfo
{
    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetName().Version is { } v
            ? $"{v.Major}.{v.Minor}.{v.Build}"
            : "1.0.0";

    public const string RepoUrl = "https://github.com/litter-thinker/winpaste";
}
