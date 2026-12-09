/**
 * [INPUT]: 依赖 Rockshot.Core（Storage/Config/Platform）、Rockshot.Linux（SecretStore/Clipboard/Hotkeys/Cloud）、Clipboard/*、Infrastructure/*
 * [OUTPUT]: AppServices（应用级服务容器，统一管理配置、数据库、剪贴板、热键、密钥与云分享）
 * [POS]: 组合根。除 UI 窗口外的所有长生命周期服务都由这里创建并统一释放。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Config;
using Rockshot.Core.Platform;
using Rockshot.Core.Storage;
using Rockshot.Linux;

namespace Rockshot.App.Shell;

internal sealed class AppServices : IDisposable
{
    public AppPaths Paths { get; }
    public DisplayCapabilities Capabilities { get; }
    public ConfigStore ConfigStore { get; }
    public RockshotConfig Config { get; set; }
    public IReadOnlyList<ConfigIssue> ConfigIssues { get; }
    public LinuxSecretStore Secrets { get; }
    public LibraryStore Store { get; }
    public PayloadStore Payloads { get; }
    public LinuxClipboardBackend ClipboardBackend { get; }
    public ClipLibrary Library { get; }
    public ClipboardMonitor ClipboardMonitor { get; }
    public LinuxHotkeyService Hotkeys { get; }
    public CloudShareService Cloud { get; }

    public event Action? ConfigChanged;

    public AppServices()
    {
        Paths = AppPaths.Default();
        Log.Initialize(Paths.LogsDir);
        Capabilities = DisplayBackendDetector.DetectCurrent();
        Log.Info($"Rockshot Linux {AppInfo.Version} starting on {Capabilities.SummaryLabel}");

        ConfigStore = new ConfigStore(Paths.ConfigFile);
        Config = ConfigStore.Load(out var issues);
        ConfigIssues = issues;
        L10n.SetLanguage(Config.General.Language);

        Secrets = new LinuxSecretStore(Paths.DataDir);
        Store = new LibraryStore(Paths.DatabaseFile);
        Payloads = new PayloadStore(Paths.ClipPayloadDir);
        ClipboardBackend = new LinuxClipboardBackend(Capabilities);
        Library = new ClipLibrary(Store, Payloads, () => Config, ClipboardBackend);
        ClipboardMonitor = new ClipboardMonitor(ClipboardBackend, Library, () => Config);
        Hotkeys = new LinuxHotkeyService(Capabilities);
        Cloud = new CloudShareService(Secrets);
    }

    public void SaveConfig()
    {
        L10n.SetLanguage(Config.General.Language);
        ConfigStore.Save(Config);
        ConfigChanged?.Invoke();
    }

    public void PlayShutter()
    {
        if (!Config.General.PlaySounds) return;
        var wav = Path.Combine(AppContext.BaseDirectory, "Assets", "shutter.wav");
        if (!File.Exists(wav)) wav = Path.Combine(AppContext.BaseDirectory, "shutter.wav");
        LinuxSystemIntegration.PlaySound(wav);
    }

    public void Dispose()
    {
        ClipboardMonitor.Dispose();
        Hotkeys.Dispose();
        Store.Dispose();
    }
}
