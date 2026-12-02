namespace WinPaste.Core;

/// <summary>
/// 应用数据目录约定。全部位于 %LOCALAPPDATA%\WinPaste，不需要管理员权限。
/// </summary>
public static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPaste");

    public static string DbPath => Path.Combine(Root, "paste.db");
    public static string SettingsPath => Path.Combine(Root, "settings.json");
    public static string ImagesDir => Path.Combine(Root, "images");
    public static string LogsDir => Path.Combine(Root, "logs");

    public static void Ensure()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ImagesDir);
        Directory.CreateDirectory(LogsDir);
    }
}
