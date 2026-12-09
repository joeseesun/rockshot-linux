/**
 * [INPUT]: 依赖 ProcessRunner、Rockshot.Core.Platform.DisplayCapabilities、SkiaSharp
 * [OUTPUT]: MonitorInfo、WindowRectInfo、LinuxDisplayTopology（多显示器与窗口枚举）
 * [POS]: 统一 X11（xrandr/wmctrl/xprop）与 Wayland（hyprctl/swaymsg/wlr-randr）的显示器与窗口几何探测。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text.Json;
using System.Text.RegularExpressions;
using Rockshot.Core.Platform;
using SkiaSharp;

namespace Rockshot.Linux;

public sealed record MonitorInfo(string Name, SKRectI Bounds, double Scale = 1.0, bool Primary = false);

public sealed record WindowRectInfo(string Id, string Title, string AppName, SKRectI Bounds, bool Active = false);

public static partial class LinuxDisplayTopology
{
    [GeneratedRegex(@"^(\S+)\s+connected\s+(primary\s+)?(\d+)x(\d+)\+(-?\d+)\+(-?\d+)", RegexOptions.Multiline)]
    private static partial Regex XrandrLine();

    public static IReadOnlyList<MonitorInfo> GetMonitors(DisplayCapabilities? caps = null)
    {
        caps ??= DisplayBackendDetector.DetectCurrent();
        if (caps.Session == DisplaySessionKind.WaylandWlroots)
        {
            var hypr = TryHyprlandMonitors();
            if (hypr.Count > 0) return hypr;
            var sway = TrySwayMonitors();
            if (sway.Count > 0) return sway;
        }
        var xrandr = TryXrandrMonitors();
        if (xrandr.Count > 0) return xrandr;
        return [new MonitorInfo("default", new SKRectI(0, 0, 1920, 1080), 1.0, true)];
    }

    public static IReadOnlyList<WindowRectInfo> GetWindows(DisplayCapabilities? caps = null)
    {
        caps ??= DisplayBackendDetector.DetectCurrent();
        if (caps.Session == DisplaySessionKind.WaylandWlroots)
        {
            var hypr = TryHyprlandWindows();
            if (hypr.Count > 0) return hypr;
            var sway = TrySwayWindows();
            if (sway.Count > 0) return sway;
        }
        if (caps.Session == DisplaySessionKind.X11)
        {
            var wm = TryWmctrlWindows();
            if (wm.Count > 0) return wm;
        }
        return [];
    }

    public static WindowRectInfo? GetActiveWindow(DisplayCapabilities? caps = null)
    {
        caps ??= DisplayBackendDetector.DetectCurrent();
        var list = GetWindows(caps);
        var active = list.FirstOrDefault(w => w.Active);
        if (active is not null) return active;

        if (caps.Session == DisplaySessionKind.X11 && ProcessRunner.Has("xdotool"))
        {
            var id = ProcessRunner.TryRunText("xdotool", ["getactivewindow"], 1500)?.Trim();
            if (!string.IsNullOrEmpty(id))
            {
                var geom = ProcessRunner.TryRunText("xdotool", ["getwindowgeometry", "--shell", id], 1500);
                var title = ProcessRunner.TryRunText("xdotool", ["getwindowname", id], 1500)?.Trim() ?? "";
                if (geom is not null && TryParseShellGeometry(geom, out var rect))
                {
                    var pid = ProcessRunner.TryRunText("xdotool", ["getwindowpid", id], 1500)?.Trim();
                    var app = ReadProcComm(pid) ?? "";
                    return new WindowRectInfo(id, title, app, rect, Active: true);
                }
            }
        }
        return list.FirstOrDefault();
    }

    public static string? ReadActiveAppName(DisplayCapabilities? caps = null) =>
        GetActiveWindow(caps)?.AppName is { Length: > 0 } name ? name.ToLowerInvariant() : null;

    private static List<MonitorInfo> TryXrandrMonitors()
    {
        if (!ProcessRunner.Has("xrandr")) return [];
        var text = ProcessRunner.TryRunText("xrandr", ["--query"], 2000);
        if (string.IsNullOrEmpty(text)) return [];
        var list = new List<MonitorInfo>();
        foreach (Match m in XrandrLine().Matches(text))
        {
            var name = m.Groups[1].Value;
            var primary = m.Groups[2].Success;
            var w = int.Parse(m.Groups[3].Value);
            var h = int.Parse(m.Groups[4].Value);
            var x = int.Parse(m.Groups[5].Value);
            var y = int.Parse(m.Groups[6].Value);
            list.Add(new MonitorInfo(name, new SKRectI(x, y, x + w, y + h), 1.0, primary));
        }
        return list;
    }

    private static List<MonitorInfo> TryHyprlandMonitors()
    {
        if (!ProcessRunner.Has("hyprctl")) return [];
        var json = ProcessRunner.TryRunText("hyprctl", ["monitors", "-j"], 2000);
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<MonitorInfo>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var name = el.GetProperty("name").GetString() ?? "monitor";
                var x = el.GetProperty("x").GetInt32();
                var y = el.GetProperty("y").GetInt32();
                var w = el.GetProperty("width").GetInt32();
                var h = el.GetProperty("height").GetInt32();
                var scale = el.TryGetProperty("scale", out var s) ? s.GetDouble() : 1.0;
                var focused = el.TryGetProperty("focused", out var f) && f.GetBoolean();
                list.Add(new MonitorInfo(name, new SKRectI(x, y, x + w, y + h), scale, focused));
            }
            return list;
        }
        catch { return []; }
    }

    private static List<MonitorInfo> TrySwayMonitors()
    {
        if (!ProcessRunner.Has("swaymsg")) return [];
        var json = ProcessRunner.TryRunText("swaymsg", ["-t", "get_outputs"], 2000);
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<MonitorInfo>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.TryGetProperty("active", out var act) && !act.GetBoolean()) continue;
                var name = el.GetProperty("name").GetString() ?? "output";
                var r = el.GetProperty("rect");
                var x = r.GetProperty("x").GetInt32();
                var y = r.GetProperty("y").GetInt32();
                var w = r.GetProperty("width").GetInt32();
                var h = r.GetProperty("height").GetInt32();
                var scale = el.TryGetProperty("scale", out var s) ? s.GetDouble() : 1.0;
                var focused = el.TryGetProperty("focused", out var f) && f.GetBoolean();
                list.Add(new MonitorInfo(name, new SKRectI(x, y, x + w, y + h), scale, focused));
            }
            return list;
        }
        catch { return []; }
    }

    private static List<WindowRectInfo> TryHyprlandWindows()
    {
        if (!ProcessRunner.Has("hyprctl")) return [];
        var json = ProcessRunner.TryRunText("hyprctl", ["clients", "-j"], 2000);
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<WindowRectInfo>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.TryGetProperty("hidden", out var hid) && hid.GetBoolean()) continue;
                var at = el.GetProperty("at");
                var sz = el.GetProperty("size");
                int x = at[0].GetInt32(), y = at[1].GetInt32(), w = sz[0].GetInt32(), h = sz[1].GetInt32();
                if (w <= 0 || h <= 0) continue;
                var addr = el.TryGetProperty("address", out var a) ? a.GetString() ?? "" : "";
                var title = el.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                var cls = el.TryGetProperty("class", out var c) ? c.GetString() ?? "" : "";
                var focusHist = el.TryGetProperty("focusHistoryID", out var fh) ? fh.GetInt32() : 99;
                list.Add(new WindowRectInfo(addr, title, cls.ToLowerInvariant(), new SKRectI(x, y, x + w, y + h), focusHist == 0));
            }
            return list;
        }
        catch { return []; }
    }

    private static List<WindowRectInfo> TrySwayWindows()
    {
        if (!ProcessRunner.Has("swaymsg")) return [];
        var json = ProcessRunner.TryRunText("swaymsg", ["-t", "get_tree"], 2000);
        if (string.IsNullOrWhiteSpace(json)) return [];
        var list = new List<WindowRectInfo>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            WalkSwayNode(doc.RootElement, list);
        }
        catch { }
        return list;
    }

    private static void WalkSwayNode(JsonElement node, List<WindowRectInfo> acc)
    {
        var type = node.TryGetProperty("type", out var tp) ? tp.GetString() : null;
        if ((type == "con" || type == "floating_con") && node.TryGetProperty("pid", out var pidEl) && pidEl.ValueKind == JsonValueKind.Number && pidEl.GetInt32() > 0)
        {
            var r = node.GetProperty("rect");
            int x = r.GetProperty("x").GetInt32(), y = r.GetProperty("y").GetInt32();
            int w = r.GetProperty("width").GetInt32(), h = r.GetProperty("height").GetInt32();
            if (w > 0 && h > 0)
            {
                var id = node.GetProperty("id").ToString();
                var title = node.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var app = node.TryGetProperty("app_id", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() ?? "" : "";
                var focused = node.TryGetProperty("focused", out var f) && f.GetBoolean();
                acc.Add(new WindowRectInfo(id, title, app.ToLowerInvariant(), new SKRectI(x, y, x + w, y + h), focused));
            }
        }
        if (node.TryGetProperty("nodes", out var nodes))
            foreach (var c in nodes.EnumerateArray()) WalkSwayNode(c, acc);
        if (node.TryGetProperty("floating_nodes", out var fnodes))
            foreach (var c in fnodes.EnumerateArray()) WalkSwayNode(c, acc);
    }

    private static List<WindowRectInfo> TryWmctrlWindows()
    {
        if (!ProcessRunner.Has("wmctrl")) return [];
        var text = ProcessRunner.TryRunText("wmctrl", ["-lGp"], 2000);
        if (string.IsNullOrWhiteSpace(text)) return [];
        var list = new List<WindowRectInfo>();
        foreach (var raw in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.Split((char[]?)null, 9, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 9) continue;
            if (!int.TryParse(parts[3], out var x) || !int.TryParse(parts[4], out var y)
                || !int.TryParse(parts[5], out var w) || !int.TryParse(parts[6], out var h))
                continue;
            if (w <= 0 || h <= 0) continue;
            var app = ReadProcComm(parts[2]) ?? "";
            list.Add(new WindowRectInfo(parts[0], parts[8].Trim(), app, new SKRectI(x, y, x + w, y + h)));
        }
        return list;
    }

    private static bool TryParseShellGeometry(string text, out SKRectI rect)
    {
        int x = 0, y = 0, w = 0, h = 0;
        foreach (var line in text.Split('\n'))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var k = line[..eq].Trim();
            if (!int.TryParse(line[(eq + 1)..].Trim(), out var v)) continue;
            switch (k)
            {
                case "X": x = v; break;
                case "Y": y = v; break;
                case "WIDTH": w = v; break;
                case "HEIGHT": h = v; break;
            }
        }
        rect = new SKRectI(x, y, x + w, y + h);
        return w > 0 && h > 0;
    }

    public static string? ReadProcComm(string? pid)
    {
        if (string.IsNullOrWhiteSpace(pid)) return null;
        try
        {
            var path = $"/proc/{pid}/comm";
            return File.Exists(path) ? File.ReadAllText(path).Trim().ToLowerInvariant() : null;
        }
        catch { return null; }
    }
}
