/**
 * [INPUT]: 依赖 System.Net.Http、System.Text.Json、Infrastructure/AppInfo & Log
 * [OUTPUT]: UpdateService（GitHub Releases 最新版本检查与打开下载页）
 * [POS]: Linux 版本更新检查服务，支持后台静默检查与设置页手动检查。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text.Json;
using Rockshot.App.Infrastructure;
using Rockshot.Linux;

namespace Rockshot.App.Updates;

internal sealed record UpdateReleaseInfo(string Tag, string DownloadUrl, bool HasUpdate);

internal static class UpdateService
{
    private const string LatestApi = "https://api.github.com/repos/joeseesun/rockshot-linux/releases/latest";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    static UpdateService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"Rockshot-Linux/{AppInfo.Version}");
    }

    public static async Task<UpdateReleaseInfo?> CheckLatestAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync(LatestApi, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var html = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() ?? AppInfo.RepoUrl : AppInfo.RepoUrl;
            var clean = tag.TrimStart('v', 'V');
            var hasUpdate = Version.TryParse(clean, out var remote) && Version.TryParse(AppInfo.Version, out var local) && remote > local;
            return new UpdateReleaseInfo(tag, html, hasUpdate);
        }
        catch (Exception e)
        {
            Log.Warn($"Update check skipped: {e.Message}");
            return null;
        }
    }

    public static void OpenReleasePage(string? url = null) =>
        LinuxSystemIntegration.OpenUrl(url ?? $"{AppInfo.RepoUrl}/releases");
}
