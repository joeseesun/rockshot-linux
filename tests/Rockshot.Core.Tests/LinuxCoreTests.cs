/**
 * [INPUT]: 依赖 Rockshot.Core.Platform、Rockshot.Core.Cloud、Rockshot.Core.Clips、Rockshot.Core.Config
 * [OUTPUT]: Linux 平台扩展单测（显示后端判定、Linux IDE/密码管理器分类、云分享 SigV4 签名与配置持久化）
 * [POS]: 验证 Linux 专属核心领域模型在任何平台上行为确定。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text;
using Rockshot.Core.Clips;
using Rockshot.Core.Cloud;
using Rockshot.Core.Config;
using Rockshot.Core.Platform;

namespace Rockshot.Core.Tests;

public class LinuxCoreTests
{
    [Fact]
    public void DetectsX11AndWaylandDesktopCapabilitiesAccurately()
    {
        var x11 = DisplayBackendDetector.Detect("x11", null, ":0", "XFCE", null, null);
        Assert.Equal(DisplaySessionKind.X11, x11.Session);
        Assert.True(x11.GlobalHotkeysNative);
        Assert.True(x11.BackgroundClipboardNative);
        Assert.True(x11.WindowPositioningSupported);
        Assert.False(x11.UsesScreenCastPortal);

        var hypr = DisplayBackendDetector.Detect("wayland", "wayland-1", ":0", "Hyprland", "sig-1", null);
        Assert.Equal(DisplaySessionKind.WaylandWlroots, hypr.Session);
        Assert.True(hypr.IsWayland);
        Assert.True(hypr.WindowEnumerationSupported);
        Assert.True(hypr.BackgroundClipboardNative);

        var kde = DisplayBackendDetector.Detect("wayland", "wayland-0", ":0", "KDE", null, null);
        Assert.Equal(DisplaySessionKind.WaylandKde, kde.Session);
        Assert.True(kde.GlobalHotkeysNative);
        Assert.True(kde.BackgroundClipboardNative);

        var gnome = DisplayBackendDetector.Detect("wayland", "wayland-0", ":0", "ubuntu:GNOME", null, null);
        Assert.Equal(DisplaySessionKind.WaylandGnome, gnome.Session);
        Assert.False(gnome.GlobalHotkeysNative);
        Assert.False(gnome.WindowPositioningSupported);
        Assert.True(gnome.UsesScreenCastPortal);

        var headless = DisplayBackendDetector.Detect(null, null, null, null, null, null);
        Assert.Equal(DisplaySessionKind.Headless, headless.Session);
    }

    [Fact]
    public void LinuxTerminalAndIdeBoostsCodeClassification()
    {
        var snap = new ClipboardSnapshot
        {
            PlainText = "git status --short",
            SourceAppId = "kitty",
        };
        Assert.Equal(ClipKind.Code, ClipClassifier.Classify(snap));
    }

    [Fact]
    public void DefaultConfigIncludesLinuxPasswordManagersAndCloudSectionRoundTrips()
    {
        var cfg = new RockshotConfig();
        Assert.Contains("keepassxc", cfg.Clipboard.ExcludedApps);
        Assert.Contains("1password", cfg.Clipboard.ExcludedApps);
        Assert.Contains("bitwarden", cfg.Clipboard.ExcludedApps);

        var dir = Path.Combine(Path.GetTempPath(), "rockshot-linux-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new ConfigStore(Path.Combine(dir, "config.toml"));
            cfg.Cloud.Provider = "s3";
            cfg.Cloud.Endpoint = "https://example.r2.cloudflarestorage.com";
            cfg.Cloud.Bucket = "shots";
            cfg.Cloud.Region = "auto";
            cfg.Cloud.AccessKeyId = "AKIAEXAMPLE";
            cfg.Cloud.PublicBaseUrl = "https://cdn.example.com";
            store.Save(cfg);

            var loaded = store.Load(out var issues);
            Assert.Empty(issues);
            Assert.Equal("s3", loaded.Cloud.Provider);
            Assert.Equal("shots", loaded.Cloud.Bucket);
            Assert.Equal("https://cdn.example.com", loaded.Cloud.PublicBaseUrl);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void AwsSigV4SignsS3PutDeterministically()
    {
        var signed = AwsSigV4.SignPut(
            "https://s3.us-east-1.amazonaws.com",
            "my-bucket",
            "us-east-1",
            "AKIAIOSFODNN7EXAMPLE",
            "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
            "2026/12/shot 1.png",
            Encoding.UTF8.GetBytes("hello"),
            "image/png",
            "https://cdn.example.com",
            new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal("20261209T120000Z", signed.AmzDate);
        Assert.StartsWith("AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/20261209/us-east-1/s3/aws4_request", signed.Authorization);
        Assert.Contains("Signature=", signed.Authorization);
        Assert.Equal("https://cdn.example.com/2026/12/shot%201.png", signed.PublicUrl);
    }
}
