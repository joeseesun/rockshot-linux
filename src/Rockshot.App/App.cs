/**
 * [INPUT]: 依赖 Avalonia、Avalonia.Themes.Fluent、Shell/AppServices & AppController、Diagnostics/SelfTest、Theme/Palette
 * [OUTPUT]: LaunchOptions、App（Avalonia 应用生命周期、托盘图标与菜单、单实例转发接入、自检入口）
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
        var menu = new NativeMenu();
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
        AddItem("Composer Studio (Bento / Slicer)", AppCommand.OpenComposer);
        AddItem(L10n.T("tray.collectPasteStack"), AppCommand.CollectPasteStack);
        AddItem(L10n.T("tray.pauseClipboard30m"), AppCommand.PauseClipboard30m);
        menu.Add(new NativeMenuItemSeparator());
        AddItem(L10n.T("tray.settings"), AppCommand.OpenSettings);
        AddItem(L10n.T("tray.quit"), AppCommand.Quit);

        WindowIcon? icon = null;
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "rockshot-icon.png");
        if (!File.Exists(iconPath)) iconPath = Path.Combine(AppContext.BaseDirectory, "rockshot-icon.png");
        if (File.Exists(iconPath))
        {
            try { icon = new WindowIcon(iconPath); } catch { }
        }

        trayIcon = new TrayIcon
        {
            ToolTipText = $"Rockshot {AppInfo.Version}",
            Menu = menu,
            Icon = icon,
            IsVisible = true,
        };
        trayIcon.Clicked += (_, _) => _ = controller.RunAsync(AppCommand.OpenClipboard);
        TrayIcon.SetIcons(this, [trayIcon]);
    }
}
