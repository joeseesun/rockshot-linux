/**
 * [INPUT]: 依赖 ProcessRunner、Rockshot.Core.Config.ShortcutAction
 * [OUTPUT]: LinuxSystemIntegration（XDG 开机启动、rockshot:// .desktop/xdg-mime 注册、hicolor 图标安装、xdg-open、notify-send、Wayland 快捷键命令生成）
 * [POS]: Linux 桌面外壳集成层，所有路径遵循 Freedesktop XDG 规范。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Config;

namespace Rockshot.Linux;

public static class LinuxSystemIntegration
{
    public const string DesktopId = "ai.qiaomu.rockshot.desktop";
    public const string IconName = "ai.qiaomu.rockshot";

    private static string XdgConfigHome =>
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } v
            ? v
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

    private static string XdgDataHome =>
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } v
            ? v
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

    public static string AutostartPath => Path.Combine(XdgConfigHome, "autostart", DesktopId);
    public static string ApplicationDesktopPath => Path.Combine(XdgDataHome, "applications", DesktopId);
    public static string UserIconPath => Path.Combine(XdgDataHome, "icons", "hicolor", "512x512", "apps", $"{IconName}.png");

    public static string ExecutablePath =>
        Environment.ProcessPath is { Length: > 0 } p ? p : "rockshot";

    public static bool IsAutostartEnabled() => File.Exists(AutostartPath);

    public static void SetAutostart(bool enabled, string? customExec = null)
    {
        var path = AutostartPath;
        if (!enabled)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var exec = customExec ?? ExecutablePath;
        File.WriteAllText(path, $"""
            [Desktop Entry]
            Type=Application
            Version=1.0
            Name=Rockshot
            Comment=Screenshot, annotation, and clipboard manager
            Exec="{exec}" --background
            Icon={IconName}
            Terminal=false
            Categories=Utility;Graphics;
            X-GNOME-Autostart-enabled=true
            """);
        EnsureDesktopIcon();
    }

    public static string EnsureUrlProtocol(string? customExec = null, string? applicationsDir = null)
    {
        var path = applicationsDir is not null
            ? Path.Combine(applicationsDir, DesktopId)
            : ApplicationDesktopPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var exec = customExec ?? ExecutablePath;
        var entry = $"""
            [Desktop Entry]
            Type=Application
            Version=1.0
            Name=Rockshot
            Comment=Screenshot, annotation, OCR, translation, and clipboard manager
            Exec="{exec}" %u
            Icon={IconName}
            Terminal=false
            StartupNotify=false
            Categories=Utility;Graphics;
            MimeType=x-scheme-handler/rockshot;
            """;
        File.WriteAllText(path, entry);
        if (applicationsDir is null)
        {
            EnsureDesktopIcon();
            if (ProcessRunner.Has("xdg-mime"))
                _ = ProcessRunner.TryRunText("xdg-mime", ["default", DesktopId, "x-scheme-handler/rockshot"], 3000);
        }
        return path;
    }

    /// <summary>将随包图标安装到 Freedesktop hicolor 主题目录，供 .desktop、notify-send 与按 IconName 查找的托盘宿主使用。</summary>
    public static string? EnsureDesktopIcon(string? sourceIconPath = null, string? iconsDir = null)
    {
        try
        {
            var src = sourceIconPath;
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
            {
                var candidate = Path.Combine(AppContext.BaseDirectory, "Assets", "rockshot-icon.png");
                if (!File.Exists(candidate))
                    candidate = Path.Combine(AppContext.BaseDirectory, "rockshot-icon.png");
                if (!File.Exists(candidate)) return null;
                src = candidate;
            }

            var target = iconsDir is not null
                ? Path.Combine(iconsDir, "hicolor", "512x512", "apps", $"{IconName}.png")
                : UserIconPath;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var srcLen = new FileInfo(src).Length;
            if (!File.Exists(target) || new FileInfo(target).Length != srcLen)
                File.Copy(src, target, overwrite: true);
            return target;
        }
        catch
        {
            return null;
        }
    }

    public static void RemoveUrlProtocol(string? applicationsDir = null)
    {
        var path = applicationsDir is not null
            ? Path.Combine(applicationsDir, DesktopId)
            : ApplicationDesktopPath;
        if (File.Exists(path)) File.Delete(path);
    }

    public static void OpenUrl(string url)
    {
        if (OperatingSystem.IsMacOS())
            _ = ProcessRunner.RunAsync("open", [url], 3000);
        else if (ProcessRunner.Has("xdg-open"))
            _ = ProcessRunner.RunAsync("xdg-open", [url], 3000);
    }

    public static void OpenFolder(string path)
    {
        var dir = File.Exists(path) ? Path.GetDirectoryName(path) ?? path : path;
        OpenUrl(dir);
    }

    public static void Notify(string title, string body)
    {
        if (ProcessRunner.Has("notify-send"))
            _ = ProcessRunner.RunAsync("notify-send", ["-a", "Rockshot", "-i", "ai.qiaomu.rockshot", title, body], 3000);
    }

    public static void PlaySound(string wavPath)
    {
        if (!File.Exists(wavPath)) return;
        if (ProcessRunner.Has("paplay"))
            _ = ProcessRunner.RunAsync("paplay", [wavPath], 3000);
        else if (ProcessRunner.Has("pw-play"))
            _ = ProcessRunner.RunAsync("pw-play", [wavPath], 3000);
        else if (ProcessRunner.Has("aplay"))
            _ = ProcessRunner.RunAsync("aplay", ["-q", wavPath], 3000);
        else if (OperatingSystem.IsMacOS() && ProcessRunner.Has("afplay"))
            _ = ProcessRunner.RunAsync("afplay", [wavPath], 3000);
    }

    /// <summary>为 GNOME / Wayland 生成可直接在系统设置中绑定的 CLI 命令。</summary>
    public static string CliCommandFor(ShortcutAction action, string binary = "rockshot") => action switch
    {
        ShortcutAction.Area => $"{binary} capture area",
        ShortcutAction.Fullscreen => $"{binary} capture fullscreen",
        ShortcutAction.RepeatArea => $"{binary} capture repeat-area",
        ShortcutAction.ActiveWindow => $"{binary} capture window",
        ShortcutAction.DelayedCapture => $"{binary} capture delayed",
        ShortcutAction.ScrollingCapture => $"{binary} capture scrolling",
        ShortcutAction.Ocr => $"{binary} capture ocr",
        ShortcutAction.Translate => $"{binary} capture translate",
        ShortcutAction.PickColor => $"{binary} tools pick-color",
        ShortcutAction.Clipboard => $"{binary} open clipboard",
        ShortcutAction.Annotate => $"{binary} open annotate",
        ShortcutAction.ComposeBento => $"{binary} open bento",
        ShortcutAction.Record => $"{binary} record",
        _ => $"{binary} settings",
    };
}
