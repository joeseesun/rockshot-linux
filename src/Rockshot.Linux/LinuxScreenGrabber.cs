/**
 * [INPUT]: 依赖 ProcessRunner、LinuxDisplayTopology、ImageCodec、Rockshot.Core.Platform.DisplayCapabilities、SkiaSharp
 * [OUTPUT]: ScreenGrabResult、LinuxScreenGrabber（全屏/显示器/区域/当前窗口像素抓取，支持 X11 与 Wayland 多后端探测）
 * [POS]: 截屏像素采集边界。按显示后端优先级依次尝试 grim / spectacle / gnome-screenshot / maim / scrot / import / ffmpeg x11grab，
 *        在无头自检或非 Linux 宿主下提供确定性兜底。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Platform;
using SkiaSharp;

namespace Rockshot.Linux;

public sealed record ScreenGrabResult(SKBitmap Bitmap, SKRectI Bounds, string Backend, string? AppName = null, string? WindowTitle = null) : IDisposable
{
    public void Dispose() => Bitmap.Dispose();
}

public static class LinuxScreenGrabber
{
    public static ScreenGrabResult GrabVirtualScreen(bool includeCursor = false, DisplayCapabilities? caps = null)
    {
        caps ??= DisplayBackendDetector.DetectCurrent();
        if (Environment.GetEnvironmentVariable("ROCKSHOT_HEADLESS_CAPTURE") == "1")
        {
            var bmp = ImageCodec.CreateDiagnosticBitmap(1920, 1080, "Rockshot Linux Headless Capture");
            return new ScreenGrabResult(bmp, new SKRectI(0, 0, 1920, 1080), "headless");
        }

        if (OperatingSystem.IsMacOS())
        {
            var mac = TryMacOsScreencapture();
            if (mac is not null) return mac;
        }

        if (caps.IsWayland)
        {
            if (TryGrim(includeCursor) is { } grim) return grim;
            if (TrySpectacle(includeCursor) is { } spec) return spec;
            if (TryGnomeScreenshot(includeCursor) is { } gnome) return gnome;
        }

        if (TryMaim(includeCursor) is { } maim) return maim;
        if (TryScrot(includeCursor) is { } scrot) return scrot;
        if (TryImageMagickImport() is { } import) return import;
        if (TryFfmpegX11Grab(includeCursor) is { } ff) return ff;

        // 无显示工具时生成明确诊断位图，防止 CI 无头环境崩溃
        var fallback = ImageCodec.CreateDiagnosticBitmap(1280, 720, "Rockshot Linux Capture Fallback");
        return new ScreenGrabResult(fallback, new SKRectI(0, 0, 1280, 720), "fallback");
    }

    public static IReadOnlyList<ScreenGrabResult> GrabAllMonitors(bool includeCursor = false, DisplayCapabilities? caps = null)
    {
        caps ??= DisplayBackendDetector.DetectCurrent();
        var monitors = LinuxDisplayTopology.GetMonitors(caps);
        using var full = GrabVirtualScreen(includeCursor, caps);
        if (monitors.Count <= 1)
            return [new ScreenGrabResult(full.Bitmap.Copy(), full.Bounds, full.Backend)];

        var minX = monitors.Min(m => m.Bounds.Left);
        var minY = monitors.Min(m => m.Bounds.Top);
        var results = new List<ScreenGrabResult>(monitors.Count);
        foreach (var mon in monitors)
        {
            var local = new SKRectI(
                mon.Bounds.Left - minX,
                mon.Bounds.Top - minY,
                mon.Bounds.Right - minX,
                mon.Bounds.Bottom - minY);
            if (local.Left < full.Bitmap.Width && local.Top < full.Bitmap.Height)
            {
                results.Add(new ScreenGrabResult(ImageCodec.Crop(full.Bitmap, local), mon.Bounds, full.Backend));
            }
        }
        return results.Count > 0 ? results : [new ScreenGrabResult(full.Bitmap.Copy(), full.Bounds, full.Backend)];
    }

    public static ScreenGrabResult GrabRegion(SKRectI region, bool includeCursor = false, DisplayCapabilities? caps = null)
    {
        caps ??= DisplayBackendDetector.DetectCurrent();
        using var full = GrabVirtualScreen(includeCursor, caps);
        var cropped = ImageCodec.Crop(full.Bitmap, region);
        return new ScreenGrabResult(cropped, region, full.Backend);
    }

    public static ScreenGrabResult GrabActiveWindow(bool includeCursor = false, DisplayCapabilities? caps = null)
    {
        caps ??= DisplayBackendDetector.DetectCurrent();
        var win = LinuxDisplayTopology.GetActiveWindow(caps);
        using var full = GrabVirtualScreen(includeCursor, caps);
        if (win is null || win.Bounds.Width <= 0 || win.Bounds.Height <= 0)
            return new ScreenGrabResult(full.Bitmap.Copy(), full.Bounds, full.Backend);
        var cropped = ImageCodec.Crop(full.Bitmap, win.Bounds);
        return new ScreenGrabResult(cropped, win.Bounds, full.Backend, win.AppName, win.Title);
    }

    private static ScreenGrabResult? TryGrim(bool includeCursor)
    {
        if (!ProcessRunner.Has("grim")) return null;
        var args = includeCursor ? new[] { "-c", "-t", "png", "-" } : new[] { "-t", "png", "-" };
        var bytes = ProcessRunner.TryRunBytes("grim", args, 5000);
        return FromPngBytes(bytes, "grim");
    }

    private static ScreenGrabResult? TryMaim(bool includeCursor)
    {
        if (!ProcessRunner.Has("maim")) return null;
        var args = includeCursor ? new[] { "-f", "png" } : new[] { "-u", "-f", "png" };
        var bytes = ProcessRunner.TryRunBytes("maim", args, 5000);
        return FromPngBytes(bytes, "maim");
    }

    private static ScreenGrabResult? TryScrot(bool includeCursor)
    {
        if (!ProcessRunner.Has("scrot")) return null;
        var tmp = TempPng();
        try
        {
            var args = includeCursor ? new[] { "-p", "-o", tmp } : new[] { "-o", tmp };
            var r = ProcessRunner.RunAsync("scrot", args, 5000).GetAwaiter().GetResult();
            return r.ExitCode == 0 && File.Exists(tmp) ? FromPngBytes(File.ReadAllBytes(tmp), "scrot") : null;
        }
        finally { TryDelete(tmp); }
    }

    private static ScreenGrabResult? TryImageMagickImport()
    {
        if (!ProcessRunner.Has("import")) return null;
        var bytes = ProcessRunner.TryRunBytes("import", ["-window", "root", "png:-"], 6000);
        return FromPngBytes(bytes, "import");
    }

    private static ScreenGrabResult? TrySpectacle(bool includeCursor)
    {
        if (!ProcessRunner.Has("spectacle")) return null;
        var tmp = TempPng();
        try
        {
            var args = includeCursor
                ? new[] { "-f", "-b", "-n", "-p", "-o", tmp }
                : new[] { "-f", "-b", "-n", "-o", tmp };
            var r = ProcessRunner.RunAsync("spectacle", args, 6000).GetAwaiter().GetResult();
            return r.ExitCode == 0 && File.Exists(tmp) ? FromPngBytes(File.ReadAllBytes(tmp), "spectacle") : null;
        }
        finally { TryDelete(tmp); }
    }

    private static ScreenGrabResult? TryGnomeScreenshot(bool includeCursor)
    {
        if (!ProcessRunner.Has("gnome-screenshot")) return null;
        var tmp = TempPng();
        try
        {
            var args = includeCursor ? new[] { "-p", "-f", tmp } : new[] { "-f", tmp };
            var r = ProcessRunner.RunAsync("gnome-screenshot", args, 6000).GetAwaiter().GetResult();
            return r.ExitCode == 0 && File.Exists(tmp) ? FromPngBytes(File.ReadAllBytes(tmp), "gnome-screenshot") : null;
        }
        finally { TryDelete(tmp); }
    }

    private static ScreenGrabResult? TryFfmpegX11Grab(bool includeCursor)
    {
        var display = Environment.GetEnvironmentVariable("DISPLAY");
        if (string.IsNullOrWhiteSpace(display) || !ProcessRunner.Has("ffmpeg")) return null;
        var tmp = TempPng();
        try
        {
            var args = new[]
            {
                "-y", "-loglevel", "error",
                "-f", "x11grab",
                "-draw_mouse", includeCursor ? "1" : "0",
                "-i", display,
                "-frames:v", "1",
                tmp,
            };
            var r = ProcessRunner.RunAsync("ffmpeg", args, 6000).GetAwaiter().GetResult();
            return r.ExitCode == 0 && File.Exists(tmp) ? FromPngBytes(File.ReadAllBytes(tmp), "ffmpeg-x11grab") : null;
        }
        finally { TryDelete(tmp); }
    }

    private static ScreenGrabResult? TryMacOsScreencapture()
    {
        if (!ProcessRunner.Has("screencapture")) return null;
        var tmp = TempPng();
        try
        {
            var r = ProcessRunner.RunAsync("screencapture", ["-x", tmp], 5000).GetAwaiter().GetResult();
            return r.ExitCode == 0 && File.Exists(tmp) ? FromPngBytes(File.ReadAllBytes(tmp), "screencapture") : null;
        }
        finally { TryDelete(tmp); }
    }

    private static ScreenGrabResult? FromPngBytes(byte[]? bytes, string backend)
    {
        if (bytes is null || bytes.Length < 32) return null;
        try
        {
            var bmp = ImageCodec.Decode(bytes);
            return new ScreenGrabResult(bmp, new SKRectI(0, 0, bmp.Width, bmp.Height), backend);
        }
        catch
        {
            return null;
        }
    }

    private static string TempPng() => Path.Combine(Path.GetTempPath(), $"rockshot-grab-{Guid.NewGuid():N}.png");
    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
