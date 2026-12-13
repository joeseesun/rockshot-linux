/**
 * [INPUT]: 依赖 ProcessRunner、LinuxDisplayTopology、Rockshot.Core.Clips.ClipboardSnapshot、Rockshot.Core.Platform.DisplayCapabilities
 * [OUTPUT]: LinuxClipboardBackend（ReadSnapshot、WriteText、WriteHtml、WriteImagePng、WriteFileUris、SendPaste、SendScrollWheel）
 * [POS]: Linux 剪贴板与输入注入边界。自动适配 Wayland（wl-paste/wl-copy/wtype/ydotool）与 X11（xclip/xdotool），
 *        尊重 x-kde-passwordManagerHint 与内部防重入标记，在非 Linux 环境可回退 pbpaste/pbcopy。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text;
using Rockshot.Core.Clips;
using Rockshot.Core.Platform;

namespace Rockshot.Linux;

public sealed class LinuxClipboardBackend
{
    public const string InternalMime = "application/x-rockshot-internal";
    private readonly DisplayCapabilities caps;

    public LinuxClipboardBackend(DisplayCapabilities? caps = null)
    {
        this.caps = caps ?? DisplayBackendDetector.DetectCurrent();
    }

    public ClipboardSnapshot? TryReadSnapshot()
    {
        if (caps.IsWayland && ProcessRunner.Has("wl-paste"))
            return ReadWayland();
        if (ProcessRunner.Has("xclip"))
            return ReadX11();
        if (OperatingSystem.IsMacOS() && ProcessRunner.Has("pbpaste"))
        {
            var text = ProcessRunner.TryRunText("pbpaste", [], 1500);
            if (string.IsNullOrEmpty(text)) return null;
            return new ClipboardSnapshot { PlainText = text };
        }
        return null;
    }

    private ClipboardSnapshot? ReadWayland()
    {
        var typesRaw = ProcessRunner.TryRunText("wl-paste", ["--list-types"], 1500);
        if (string.IsNullOrWhiteSpace(typesRaw)) return null;
        var types = typesRaw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (types.Contains(InternalMime)) return null;
        if (types.Contains("x-kde-passwordManagerHint"))
        {
            var hint = ProcessRunner.TryRunText("wl-paste", ["--no-newline", "--type", "x-kde-passwordManagerHint"], 1000);
            if (string.Equals(hint?.Trim(), "secret", StringComparison.OrdinalIgnoreCase)) return null;
        }

        return BuildSnapshot(
            types,
            mime => ProcessRunner.TryRunBytes("wl-paste", ["--no-newline", "--type", mime], 2500),
            sourceApp: LinuxDisplayTopology.ReadActiveAppName(caps));
    }

    private ClipboardSnapshot? ReadX11()
    {
        var typesRaw = ProcessRunner.TryRunText("xclip", ["-o", "-selection", "clipboard", "-t", "TARGETS"], 1500);
        if (string.IsNullOrWhiteSpace(typesRaw)) return null;
        var types = typesRaw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (types.Contains(InternalMime)) return null;
        if (types.Contains("x-kde-passwordManagerHint"))
        {
            var hint = ProcessRunner.TryRunText("xclip", ["-o", "-selection", "clipboard", "-t", "x-kde-passwordManagerHint"], 1000);
            if (string.Equals(hint?.Trim(), "secret", StringComparison.OrdinalIgnoreCase)) return null;
        }

        return BuildSnapshot(
            types,
            mime => ProcessRunner.TryRunBytes("xclip", ["-o", "-selection", "clipboard", "-t", mime], 2500),
            sourceApp: LinuxDisplayTopology.ReadActiveAppName(caps));
    }

    private static ClipboardSnapshot? BuildSnapshot(
        HashSet<string> types,
        Func<string, byte[]?> readMime,
        string? sourceApp)
    {
        List<string> filePaths = [];
        if (types.Contains("text/uri-list"))
        {
            var uriBytes = readMime("text/uri-list");
            if (uriBytes is not null)
            {
                foreach (var line in Encoding.UTF8.GetString(uriBytes).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.StartsWith('#')) continue;
                    if (Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.IsFile)
                        filePaths.Add(uri.LocalPath);
                }
            }
        }

        byte[]? pngBytes = null;
        if (types.Contains("image/png"))
            pngBytes = readMime("image/png");
        else if (types.Contains("image/jpeg"))
        {
            var jpg = readMime("image/jpeg");
            if (jpg is not null)
            {
                try
                {
                    using var bmp = ImageCodec.Decode(jpg);
                    pngBytes = ImageCodec.Encode(bmp, Rockshot.Core.Config.ImageFormat.Png);
                }
                catch { }
            }
        }

        string? plainText = null;
        if (types.Contains("text/plain;charset=utf-8"))
        {
            var b = readMime("text/plain;charset=utf-8");
            if (b is not null) plainText = Encoding.UTF8.GetString(b);
        }
        else if (types.Contains("UTF8_STRING"))
        {
            var b = readMime("UTF8_STRING");
            if (b is not null) plainText = Encoding.UTF8.GetString(b);
        }
        else if (types.Contains("text/plain"))
        {
            var b = readMime("text/plain");
            if (b is not null) plainText = Encoding.UTF8.GetString(b);
        }

        string? html = null;
        if (types.Contains("text/html"))
        {
            var b = readMime("text/html");
            if (b is not null) html = Encoding.UTF8.GetString(b);
        }

        if (filePaths.Count == 0 && pngBytes is null && string.IsNullOrEmpty(plainText) && string.IsNullOrEmpty(html))
            return null;

        int? imgW = null, imgH = null;
        if (pngBytes is not null && Rockshot.Core.Text.PngHeader.TryReadDimensions(pngBytes, out var w, out var h))
        {
            imgW = w;
            imgH = h;
        }

        var reps = new List<ClipRepresentation>();
        if (!string.IsNullOrEmpty(plainText))
            reps.Add(new ClipRepresentation("text/plain;charset=utf-8", Encoding.UTF8.GetBytes(plainText)));
        if (!string.IsNullOrEmpty(html))
            reps.Add(new ClipRepresentation("text/html", Encoding.UTF8.GetBytes(html)));
        if (pngBytes is { Length: > 0 })
            reps.Add(new ClipRepresentation("PNG", pngBytes));

        return new ClipboardSnapshot
        {
            PlainText = plainText,
            HasRichText = !string.IsNullOrEmpty(html),
            ImagePng = pngBytes,
            ImageWidth = imgW,
            ImageHeight = imgH,
            FilePaths = filePaths,
            SourceAppId = sourceApp,
            SourceAppName = sourceApp,
            Representations = reps,
        };
    }

    public bool WriteText(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (caps.IsWayland && ProcessRunner.Has("wl-copy"))
            return ProcessRunner.WriteStdinDetached("wl-copy", ["--type", "text/plain;charset=utf-8"], bytes);
        if (ProcessRunner.Has("xclip"))
            return ProcessRunner.WriteStdinDetached("xclip", ["-i", "-selection", "clipboard", "-t", "text/plain;charset=utf-8"], bytes);
        if (OperatingSystem.IsMacOS() && ProcessRunner.Has("pbcopy"))
            return ProcessRunner.WriteStdinDetached("pbcopy", [], bytes);
        return false;
    }

    public bool WriteHtml(string html, string plainFallback)
    {
        var bytes = Encoding.UTF8.GetBytes(html);
        if (caps.IsWayland && ProcessRunner.Has("wl-copy"))
            return ProcessRunner.WriteStdinDetached("wl-copy", ["--type", "text/html"], bytes);
        if (ProcessRunner.Has("xclip"))
            return ProcessRunner.WriteStdinDetached("xclip", ["-i", "-selection", "clipboard", "-t", "text/html"], bytes);
        return WriteText(plainFallback);
    }

    public bool WriteImagePng(byte[] pngBytes)
    {
        if (caps.IsWayland && ProcessRunner.Has("wl-copy"))
            return ProcessRunner.WriteStdinDetached("wl-copy", ["--type", "image/png"], pngBytes, 3000);
        if (ProcessRunner.Has("xclip"))
            return ProcessRunner.WriteStdinDetached("xclip", ["-i", "-selection", "clipboard", "-t", "image/png"], pngBytes, 3000);
        return false;
    }

    public bool WriteFileUris(IReadOnlyList<string> paths)
    {
        var uriList = string.Join("\r\n", paths.Select(p => new Uri(Path.GetFullPath(p)).AbsoluteUri)) + "\r\n";
        var bytes = Encoding.UTF8.GetBytes(uriList);
        if (caps.IsWayland && ProcessRunner.Has("wl-copy"))
            return ProcessRunner.WriteStdinDetached("wl-copy", ["--type", "text/uri-list"], bytes);
        if (ProcessRunner.Has("xclip"))
            return ProcessRunner.WriteStdinDetached("xclip", ["-i", "-selection", "clipboard", "-t", "text/uri-list"], bytes);
        return false;
    }

    public bool SendPaste()
    {
        if (!caps.IsWayland && ProcessRunner.Has("xdotool"))
            return ProcessRunner.RunAsync("xdotool", ["key", "--clearmodifiers", "ctrl+v"], 1500).GetAwaiter().GetResult().ExitCode == 0;
        if (caps.IsWayland && ProcessRunner.Has("wtype"))
            return ProcessRunner.RunAsync("wtype", ["-M", "ctrl", "v", "-m", "ctrl"], 1500).GetAwaiter().GetResult().ExitCode == 0;
        if (ProcessRunner.Has("ydotool"))
            return ProcessRunner.RunAsync("ydotool", ["key", "29:1", "47:1", "47:0", "29:0"], 1500).GetAwaiter().GetResult().ExitCode == 0;
        return false;
    }

    public bool SendScrollWheelDown(int clicks = 3)
    {
        if (!caps.IsWayland && ProcessRunner.Has("xdotool"))
            return ProcessRunner.RunAsync("xdotool", ["click", "--repeat", clicks.ToString(), "5"], 1500).GetAwaiter().GetResult().ExitCode == 0;
        if (ProcessRunner.Has("ydotool"))
            return ProcessRunner.RunAsync("ydotool", ["mousemove", "-w", "--", "0", (-clicks).ToString()], 1500).GetAwaiter().GetResult().ExitCode == 0;
        return false;
    }

    /// <summary>将指针定位到选区安全内点后再注入滚轮事件，避免落在滚动条或悬浮 HUD 上失效。</summary>
    public bool SendScrollWheelDownAt(int x, int y, int clicks = 3)
    {
        if (!caps.IsWayland && ProcessRunner.Has("xdotool"))
            return ProcessRunner.RunAsync("xdotool", ["mousemove", "--sync", x.ToString(), y.ToString(), "click", "--repeat", clicks.ToString(), "5"], 1500).GetAwaiter().GetResult().ExitCode == 0;
        if (ProcessRunner.Has("ydotool"))
            return ProcessRunner.RunAsync("ydotool", ["mousemove", "-w", "--", "0", (-clicks).ToString()], 1500).GetAwaiter().GetResult().ExitCode == 0;
        return false;
    }
}
