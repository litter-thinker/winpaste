using System.Text.Json;

namespace WinPaste.Core;

/// <summary>用户设置。存 JSON 而非数据库，便于手改与备份。</summary>
public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    public string HotkeyId { get; set; } = "alt_v";
    public int MaxTextItems { get; set; } = 50;

    /// <summary>选中卡片后是否自动补一次 Ctrl+V，粘到刚才那个窗口里。</summary>
    public bool PasteOnEnter { get; set; } = true;

    /// <summary>开机自启。</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>面板高度占工作区的百分比，用户可拖动顶部横条调整。</summary>
    public double PanelHeightPercent { get; set; } = 32;

    /// <summary>毛玻璃背景。系统不支持时自动退回纯白。</summary>
    public bool GlassEffect { get; set; } = true;

    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new AppSettings();

            var json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json);
            return loaded ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Log.Error("读取设置失败，使用默认值", ex);
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        try
        {
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
        }
        catch (Exception ex)
        {
            Log.Error("保存设置失败", ex);
        }
    }
}
