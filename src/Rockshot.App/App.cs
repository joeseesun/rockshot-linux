/**
 * [INPUT]: 依赖 Avalonia、Avalonia.Themes.Fluent、SkiaSharp、Shell/AppServices & AppController、Diagnostics/SelfTest、Theme/Palette、Rockshot.Linux
 * [OUTPUT]: LaunchOptions、App（Avalonia 应用生命周期、托盘图标与菜单即时多语刷新、单实例转发接入、自检入口）
 * [POS]: Avalonia 桌面进程外壳。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Rockshot.App.Diagnostics;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.App.Theme;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App;

internal sealed record LaunchOptions(bool Background, string? SelfTestDir, string[] Args, LinuxSingleInstance? Instance);

internal sealed class App : Application
{
    public static LaunchOptions? Options { get; set; }

    private AppServices? services;
    private AppController? controller;
    private TrayIcon? trayIcon;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Palette.Apply(this);
        ActualThemeVariantChanged += (_, _) => Palette.Apply(this);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var opts = Options ?? new LaunchOptions(false, null, [], null);

            services = new AppServices();
            controller = new AppController(services)
            {
                RequestQuit = () => desktop.Shutdown(0),
            };

            desktop.Exit += (_, _) =>
            {
                trayIcon?.Dispose();
                controller.Panel.AllowRealClose = true;
                controller.Dispose();
                services.Dispose();
                opts.Instance?.Dispose();
            };

            if (opts.SelfTestDir is not null)
            {
                base.OnFrameworkInitializationCompleted();
                Dispatcher.UIThread.Post(() => _ = RunSelfTestAsync(desktop, opts.SelfTestDir));
                return;
            }

            SetupTrayIcon();
            services.ConfigChanged += () => Dispatcher.UIThread.Post(RefreshTrayMenu);
            opts.Instance?.Listen(args => Dispatcher.UIThread.Post(() => controller.HandleExternalArgs(args)));
            controller.Start(opts.Background);

            if (opts.Args.Length > 0 && !opts.Background)
                controller.HandleExternalArgs(opts.Args);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task RunSelfTestAsync(IClassicDesktopStyleApplicationLifetime desktop, string outDir)
    {
        var exitCode = 1;
        try
        {
            var test = new SelfTest(services!, controller!, outDir);
            exitCode = await test.RunAsync();
        }
        catch (Exception e)
        {
            Log.Error("SelfTest crashed", e);
            Console.Error.WriteLine(e);
            exitCode = 1;
        }
        finally
        {
            desktop.Shutdown(exitCode);
        }
    }

    private void SetupTrayIcon()
    {
        if (controller is null) return;
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "rockshot-icon.png");
        if (!File.Exists(iconPath)) iconPath = Path.Combine(AppContext.BaseDirectory, "rockshot-icon.png");
        if (File.Exists(iconPath))
            LinuxSystemIntegration.EnsureDesktopIcon(iconPath);

        trayIcon = new TrayIcon
        {
            ToolTipText = $"Rockshot {AppInfo.Version}",
            Menu = BuildTrayMenu(),
            Icon = LoadTrayIcon(iconPath),
            IsVisible = true,
        };
        trayIcon.Clicked += (_, _) => _ = controller.RunAsync(AppCommand.OpenClipboard);
        TrayIcon.SetIcons(this, [trayIcon]);
    }

    private void RefreshTrayMenu()
    {
        if (trayIcon is null || controller is null) return;
        trayIcon.Menu = BuildTrayMenu();
    }

    private NativeMenu BuildTrayMenu()
    {
        var menu = new NativeMenu();
        if (controller is null) return menu;

        void AddItem(string header, AppCommand cmd)
        {
            var mi = new NativeMenuItem(header);
            mi.Click += (_, _) => _ = controller.RunAsync(cmd);
            menu.Add(mi);
        }

        AddItem(L10n.T("tray.captureArea"), AppCommand.CaptureArea);
        AddItem(L10n.T("tray.captureFullscreen"), AppCommand.CaptureFullscreen);
        AddItem(L10n.T("tray.captureWindow"), AppCommand.CaptureWindow);
        AddItem(L10n.T("tray.captureText"), AppCommand.CaptureText);
        AddItem(L10n.T("tray.translate"), AppCommand.Translate);
        AddItem(L10n.T("tray.record"), AppCommand.Record);
        menu.Add(new NativeMenuItemSeparator());
        AddItem(L10n.T("tray.openClipboard"), AppCommand.OpenClipboard);
        AddItem(L10n.T("tray.openAnnotate"), AppCommand.OpenAnnotate);
        AddItem(L10n.T("tray.openComposer"), AppCommand.OpenComposer);
        AddItem(L10n.T("tray.collectPasteStack"), AppCommand.CollectPasteStack);
        AddItem(L10n.T("tray.pauseClipboard30m"), AppCommand.PauseClipboard30m);
        menu.Add(new NativeMenuItemSeparator());
        AddItem(L10n.T("tray.settings"), AppCommand.OpenSettings);
        AddItem(L10n.T("tray.quit"), AppCommand.Quit);
        return menu;
    }

    /// <summary>缩放为 64×64 PNG 供 StatusNotifierItem IconPixmap 传输，避免把 1024×1024（4 MB ARGB）直接塞进 D-Bus。</summary>
    private static WindowIcon? LoadTrayIcon(string iconPath)
    {
        if (!File.Exists(iconPath)) return null;
        try
        {
            using var src = SKBitmap.Decode(iconPath);
            if (src is not null && (src.Width > 64 || src.Height > 64))
            {
                var info = new SKImageInfo(64, 64, SKColorType.Rgba8888, SKAlphaType.Premul);
                using var scaled = src.Resize(info, SKFilterQuality.High);
                if (scaled is not null)
                {
                    using var img = SKImage.FromBitmap(scaled);
                    using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                    using var ms = new MemoryStream(data.ToArray());
                    return new WindowIcon(ms);
                }
            }
            return new WindowIcon(iconPath);
        }
        catch
        {
            try { return new WindowIcon(iconPath); } catch { return null; }
        }
    }
}
