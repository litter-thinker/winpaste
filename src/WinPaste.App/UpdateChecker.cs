using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Diagnostics;

namespace WinPaste.App;

internal sealed record UpdateInfo(string Version, string Url, string Notes);

/// <summary>
/// 版本检查。读取一个静态 JSON（version.json），比对版本号。
/// 不需要账号、不需要服务器，一个静态文件即可。
/// </summary>
internal static class UpdateChecker
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(8) };

    public static async Task<(UpdateInfo? Info, string? Error)> CheckAsync(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return (null, "还没有配置更新地址。");

        try
        {
            // 加个时间戳，绕过可能的 CDN 缓存
            var url = endpoint + (endpoint.Contains('?') ? "&" : "?") + "t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var json = await Client.GetStringAsync(url).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var versionText = root.TryGetProperty("version", out var v) ? v.GetString() : null;
            var downloadUrl = root.TryGetProperty("url", out var u) ? u.GetString() : null;
            var notes = root.TryGetProperty("notes", out var n) ? n.GetString() : "";

            if (string.IsNullOrWhiteSpace(versionText) || string.IsNullOrWhiteSpace(downloadUrl))
                return (null, "更新信息格式不正确。");

            if (!Version.TryParse(versionText, out var remote))
                return (null, $"版本号无法识别：{versionText}");

            if (!Version.TryParse(AppInfo.Version, out var local))
                return (null, "本地版本号无法识别。");

            return remote > local
                ? (new UpdateInfo(versionText, downloadUrl, notes ?? ""), null)
                : (null, null);
        }
        catch (Exception ex)
        {
            return (null, "检查更新失败：" + ex.Message);
        }
    }

    public static async Task<string> DownloadAsync(string url, string targetPath)
    {
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        await using var target = File.Create(targetPath);
        await source.CopyToAsync(target).ConfigureAwait(false);

        return targetPath;
    }

    public static void LaunchInstaller(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
