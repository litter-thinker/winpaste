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

    /// <summary>匿名设备标识，首次运行时生成，用于统计与将来的授权绑定。与个人身份无关。</summary>
    public string DeviceId { get; set; } = "";

    /// <summary>是否发送匿名使用统计（设备标识 + 版本号，绝不包含剪贴板内容）。</summary>
    public bool TelemetryEnabled { get; set; } = true;

    /// <summary>首次运行是否已告知匿名统计（合规要求，只提示一次）。</summary>
    public bool PrivacyNoticeShown { get; set; }

    /// <summary>
    /// version.json 的地址。留空则关闭更新检查。
    /// 注意：raw.githubusercontent.com 和 jsDelivr 在国内多数网络不可达（实测 HTTP 000），
    /// 建议用 Gitee 原始文件地址或对象存储（OSS/COS）的公网 URL。
    /// </summary>
    public string UpdateEndpoint { get; set; } = "";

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
