/**
 * [INPUT]: 依赖 Avalonia、Rockshot.Core（Config/Platform）、Rockshot.Linux.LinuxSystemIntegration、Theme/Palette & UiKit
 * [OUTPUT]: WelcomeWindow（首次启动引导：快捷键一览、X11/Wayland 桌面能力诊断、Wayland CLI 快捷绑定入口）
 * [POS]: 新用户首次引导页，清晰呈现本机 Linux 桌面会话能力与一键打开设置。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Config;
using Rockshot.Core.Platform;
using Rockshot.Linux;

namespace Rockshot.App.Onboarding;

internal sealed class WelcomeWindow : Window
{
    public WelcomeWindow(RockshotConfig config, DisplayCapabilities caps, Action openSettings)
    {
        Title = "Welcome to Rockshot for Linux";
        Width = 640;
        Height = 520;
        CanResize = false;
        Background = Palette.BWindowBg;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var shortcutsGrid = new StackPanel { Spacing = 6 };
        foreach (var act in new[]
        {
            ShortcutAction.Area, ShortcutAction.Fullscreen, ShortcutAction.Ocr,
            ShortcutAction.Translate, ShortcutAction.Clipboard, ShortcutAction.Annotate,
            ShortcutAction.ComposeBento, ShortcutAction.Record,
        })
        {
            var row = new DockPanel();
            var right = UiKit.Pill(config.Shortcuts.GetValueOrDefault(act, act.Default()));
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            row.Children.Add(new TextBlock
            {
                Text = $"{act}  ({LinuxSystemIntegration.CliCommandFor(act)})",
                FontSize = 12,
                Foreground = Palette.BText,
                VerticalAlignment = VerticalAlignment.Center,
            });
            shortcutsGrid.Children.Add(row);
        }

        var envCard = UiKit.Card(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = $"Desktop Session: {caps.SummaryLabel}", FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText },
                new TextBlock
                {
                    Text = caps.GlobalHotkeysNative
                        ? "Native X11 global hotkeys, background clipboard, and window snap are active."
                        : "Wayland detected: bind desktop shortcuts directly to `rockshot capture area`, `rockshot open clipboard`, etc.",
                    FontSize = 12,
                    Foreground = Palette.BTextMuted,
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock
                {
                    Text = $"OCR (tesseract): {(LinuxOcrEngine.IsAvailable ? "Ready" : "Not installed")}  ·  Recorder (ffmpeg/wf-recorder): {(LinuxMediaRecorder.CanRecordVideo ? "Ready" : "GIF fallback")}",
                    FontSize = 11.5,
                    Foreground = Palette.BTextMuted,
                },
            },
        });

        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = $"Rockshot {AppInfo.Version} for Linux", FontSize = 22, FontWeight = FontWeight.Bold, Foreground = Palette.BText },
                new TextBlock { Text = "Screenshot, annotation, OCR, Bob-style translation, and clipboard library in one fast Linux app.", FontSize = 13, Foreground = Palette.BTextMuted, TextWrapping = TextWrapping.Wrap },
                envCard,
                UiKit.Card(shortcutsGrid),
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children =
                    {
                        UiKit.ActionButton(L10n.T("tray.settings"), () => { openSettings(); Close(); }, height: 34),
                        UiKit.ActionButton("Get Started", Close, primary: true, height: 34),
                    },
                },
            },
        };
    }

    public static void ShowOnce(string dataDir, RockshotConfig config, DisplayCapabilities caps, Action openSettings)
    {
        var marker = Path.Combine(dataDir, ".welcomed");
        if (File.Exists(marker)) return;
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(marker, AppInfo.Version);
        new WelcomeWindow(config, caps, openSettings).Show();
    }
}
