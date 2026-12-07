using System.Net.Http;
using System.Text;
using System.Text.Json;
using WinPaste.Core;

namespace WinPaste.App;

/// <summary>
/// 匿名使用统计。只上报设备标识、版本、事件名和系统版本，
/// 绝不包含剪贴板内容、窗口标题、文件路径。
///
/// 上报地址为空时完全不上报（默认如此），等部署好服务端再填。
/// 用户可以在托盘菜单里关闭。
/// </summary>
internal static class Telemetry
{
    /// <summary>统计服务地址，形如 https://xxx.workers.dev/ping。留空则不上报。</summary>
    public static string Endpoint { get; set; } = "";

    public static bool Enabled { get; set; } = true;

    public static string DeviceId { get; set; } = "";

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    private static long _lastPingTicks;

    public static void Ping(string eventName, bool throttle = true)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(Endpoint)) return;
        if (string.IsNullOrEmpty(DeviceId)) return;

        // 启动类事件节流：10 分钟内不重复上报，避免频繁开关面板刷量
        if (throttle)
        {
            var now = DateTime.UtcNow.Ticks;
            var last = Interlocked.Read(ref _lastPingTicks);
            if (now - last < TimeSpan.FromMinutes(10).Ticks) return;
            Interlocked.Exchange(ref _lastPingTicks, now);
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var payload = new
                {
                    device = DeviceId,
                    version = AppInfo.Version,
                    eventName,
                    os = Environment.OSVersion.Version.ToString(),
                    ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                };

                var json = JsonSerializer.Serialize(payload);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await Client.PostAsync(Endpoint, content).ConfigureAwait(false);
                _ = response.StatusCode;
            }
            catch
            {
                // 统计失败绝不影响主流程，也不写日志刷屏
            }
        });
    }
}
