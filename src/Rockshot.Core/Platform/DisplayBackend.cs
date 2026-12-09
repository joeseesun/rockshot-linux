/**
 * [INPUT]: 依赖环境变量 XDG_SESSION_TYPE、WAYLAND_DISPLAY、DISPLAY、XDG_CURRENT_DESKTOP、HYPRLAND_INSTANCE_SIGNATURE、SWAYSOCK
 * [OUTPUT]: DisplaySessionKind、DisplayCapabilities、DisplayBackendDetector（纯环境判定，可单测）
 * [POS]: Linux 显示后端能力模型。把 X11 与 Wayland（wlroots / KDE / GNOME）的能力差异收口到一个不可变类型，
 *        所有界面与服务只读 Capabilities，不在业务代码里散落环境变量判断。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Platform;

public enum DisplaySessionKind
{
    X11,
    WaylandWlroots,
    WaylandKde,
    WaylandGnome,
    WaylandOther,
    Headless,
}

public sealed record DisplayCapabilities(
    DisplaySessionKind Session,
    string DesktopName,
    bool GlobalHotkeysNative,
    bool BackgroundClipboardNative,
    bool WindowEnumerationSupported,
    bool WindowPositioningSupported,
    bool InputInjectionNative,
    bool UsesScreenCastPortal)
{
    public bool IsWayland => Session is DisplaySessionKind.WaylandWlroots
        or DisplaySessionKind.WaylandKde
        or DisplaySessionKind.WaylandGnome
        or DisplaySessionKind.WaylandOther;

    public string SummaryLabel => Session switch
    {
        DisplaySessionKind.X11 => "X11 (Full native integration)",
        DisplaySessionKind.WaylandWlroots => $"Wayland / {DesktopName} (wlr protocols)",
        DisplaySessionKind.WaylandKde => "Wayland / KDE Plasma (Portal + data-control)",
        DisplaySessionKind.WaylandGnome => "Wayland / GNOME (Portal; CLI shortcut binding recommended)",
        DisplaySessionKind.WaylandOther => $"Wayland / {DesktopName} (Portal)",
        _ => "Headless / Offscreen",
    };
}

public static class DisplayBackendDetector
{
    public static DisplayCapabilities DetectCurrent() => Detect(
        Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
        Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
        Environment.GetEnvironmentVariable("DISPLAY"),
        Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"),
        Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE"),
        Environment.GetEnvironmentVariable("SWAYSOCK"));

    public static DisplayCapabilities Detect(
        string? sessionType,
        string? waylandDisplay,
        string? x11Display,
        string? currentDesktop,
        string? hyprlandSig,
        string? swaySock)
    {
        var desktop = string.IsNullOrWhiteSpace(currentDesktop) ? "Linux" : currentDesktop.Trim();
        var desktopLower = desktop.ToLowerInvariant();
        var isWayland = string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(waylandDisplay);
        var isX11 = string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase)
            || (!isWayland && !string.IsNullOrWhiteSpace(x11Display));

        if (isWayland)
        {
            if (!string.IsNullOrWhiteSpace(hyprlandSig) || !string.IsNullOrWhiteSpace(swaySock)
                || desktopLower.Contains("hyprland") || desktopLower.Contains("sway") || desktopLower.Contains("river") || desktopLower.Contains("wayfire"))
            {
                return new DisplayCapabilities(
                    DisplaySessionKind.WaylandWlroots, desktop,
                    GlobalHotkeysNative: false,
                    BackgroundClipboardNative: true,
                    WindowEnumerationSupported: true,
                    WindowPositioningSupported: true,
                    InputInjectionNative: false,
                    UsesScreenCastPortal: true);
            }
            if (desktopLower.Contains("kde") || desktopLower.Contains("plasma"))
            {
                return new DisplayCapabilities(
                    DisplaySessionKind.WaylandKde, desktop,
                    GlobalHotkeysNative: true,
                    BackgroundClipboardNative: true,
                    WindowEnumerationSupported: false,
                    WindowPositioningSupported: true,
                    InputInjectionNative: false,
                    UsesScreenCastPortal: true);
            }
            if (desktopLower.Contains("gnome") || desktopLower.Contains("ubuntu") || desktopLower.Contains("pop"))
            {
                return new DisplayCapabilities(
                    DisplaySessionKind.WaylandGnome, desktop,
                    GlobalHotkeysNative: false,
                    BackgroundClipboardNative: false,
                    WindowEnumerationSupported: false,
                    WindowPositioningSupported: false,
                    InputInjectionNative: false,
                    UsesScreenCastPortal: true);
            }
            return new DisplayCapabilities(
                DisplaySessionKind.WaylandOther, desktop,
                GlobalHotkeysNative: false,
                BackgroundClipboardNative: false,
                WindowEnumerationSupported: false,
                WindowPositioningSupported: false,
                InputInjectionNative: false,
                UsesScreenCastPortal: true);
        }

        if (isX11)
        {
            return new DisplayCapabilities(
                DisplaySessionKind.X11, desktop,
                GlobalHotkeysNative: true,
                BackgroundClipboardNative: true,
                WindowEnumerationSupported: true,
                WindowPositioningSupported: true,
                InputInjectionNative: true,
                UsesScreenCastPortal: false);
        }

        return new DisplayCapabilities(
            DisplaySessionKind.Headless, desktop,
            GlobalHotkeysNative: false,
            BackgroundClipboardNative: false,
            WindowEnumerationSupported: false,
            WindowPositioningSupported: false,
            InputInjectionNative: false,
            UsesScreenCastPortal: false);
    }
}
