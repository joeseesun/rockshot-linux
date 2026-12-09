/**
 * [INPUT]: 依赖 Avalonia、Rockshot.Linux（SingleInstance/ScreenGrabber/ImageCodec）、Rockshot.Core.Input.DeepLink
 * [OUTPUT]: Program.Main（CLI 路由、无界面全屏截图、单实例 Unix Socket 转发、Avalonia 启动、--selftest）
 * [POS]: Linux 应用入口，命令行接口与 macOS / Windows 保持 100% 统一。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Input;
using Rockshot.Linux;

namespace Rockshot.App;

internal static class Program
{
    private const string Usage = """
        Usage: rockshot <command>

          capture area|fullscreen|window|repeat-area|delayed|scrolling|ocr|translate
          capture fullscreen -o <file.png|jpg|webp>   capture without the UI and exit
          record                                      start or stop screen recording
          open annotate|clipboard|combine|slicer|bento [--file <path>]...
          tools pick-color|measure
          settings [general|capture|quick-access|clipboard|shortcuts|translate|advanced|about]
          rockshot://<route>                          same routes as macOS and Windows
          --background | --clipboard | --selftest <dir>
          version | help
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        switch (args.FirstOrDefault())
        {
            case "capture" when args.Contains("-o"):
                return HeadlessCapture(args);
            case "version" or "--version" or "-v":
                Console.WriteLine(AppInfo.Version);
                return 0;
            case "help" or "--help" or "-h":
                Console.WriteLine(Usage);
                return 0;
        }

        if (args.Length > 0 && !args[0].StartsWith("--") && DeepLink.FromArgs(args) is null)
        {
            Console.Error.WriteLine($"Unknown command: {string.Join(' ', args)}\n\n{Usage}");
            return 2;
        }

        string? selfTest = null;
        var selfIndex = Array.IndexOf(args, "--selftest");
        LinuxSingleInstance? instance = null;

        if (selfIndex >= 0)
        {
            selfTest = Path.GetFullPath(args.ElementAtOrDefault(selfIndex + 1) ?? "selftest");
            Directory.CreateDirectory(selfTest);
            Environment.SetEnvironmentVariable("ROCKSHOT_DATA_DIR", Path.Combine(selfTest, "data"));
            Environment.SetEnvironmentVariable("ROCKSHOT_CONFIG", Path.Combine(selfTest, "data", "config.toml"));
        }
        else
        {
            instance = new LinuxSingleInstance();
            if (!instance.TryAcquire())
            {
                instance.Forward(args);
                instance.Dispose();
                return 0;
            }
        }

        App.Options = new LaunchOptions(args.Contains("--background"), selfTest, args, instance);

        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .StartWithClassicDesktopLifetime(args);
    }

    private static int HeadlessCapture(string[] args)
    {
        var outIndex = Array.IndexOf(args, "-o");
        var output = outIndex >= 0 ? args.ElementAtOrDefault(outIndex + 1) : null;
        if (args.ElementAtOrDefault(1) != "fullscreen" || string.IsNullOrWhiteSpace(output))
        {
            Console.Error.WriteLine("usage: rockshot capture fullscreen -o <file.png|jpg|webp>");
            return 2;
        }
        try
        {
            using var screen = LinuxScreenGrabber.GrabVirtualScreen(includeCursor: false);
            var fullPath = Path.GetFullPath(output);
            ImageCodec.Save(screen.Bitmap, fullPath, ImageCodec.FormatFor(fullPath));
            Console.WriteLine($"{screen.Bounds.Width}x{screen.Bounds.Height} [{screen.Backend}] {fullPath}");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }
}
