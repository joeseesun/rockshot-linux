/**
 * [INPUT]: 依赖 Shell/AppServices & AppController、Annotate/*、Composer/*、Pin/*、Settings/*、Onboarding/*、Translate/*、Rockshot.Linux
 * [OUTPUT]: SelfTest.RunAsync（全链路自动化自检：验证数据/剪贴/截图/标注/Mockup/拼图/切片/钉图/翻译/设置/深链，导出每页真实 PNG 与 results.json）
 * [POS]: Linux CI（ubuntu-latest + xvfb-run）与本地验收的实证探针。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text.Json;
using Avalonia.Controls;
using Rockshot.App.Annotate;
using Rockshot.App.Composer;
using Rockshot.App.Infrastructure;
using Rockshot.App.Onboarding;
using Rockshot.App.Pin;
using Rockshot.App.Settings;
using Rockshot.App.Shell;
using Rockshot.App.Translate;
using Rockshot.Core.Annotate;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Media;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Diagnostics;

internal sealed class SelfTest(AppServices services, AppController controller, string outDir)
{
    private sealed record Check(string Name, bool Ok, bool Critical, string Detail);

    private readonly List<Check> checks = [];

    public async Task<int> RunAsync()
    {
        services.Config.General.ExportLocation = Path.Combine(outDir, "exports");
        services.Config.QuickAccess.AutoDismiss = false;

        await Step("clipboard.ingest", true, ClipboardIngestAsync);
        await Step("capture.fullscreen", true, CaptureAsync);
        await Step("window.panel", true, PanelAsync);
        await Step("panel.slash", true, SlashSearchAsync);
        await Step("window.annotate", true, AnnotateAsync);
        await Step("window.annotate.extras", true, AnnotateExtrasAsync);
        await Step("annotate.adjust", true, AdjustAsync);
        await Step("composer", true, ComposerAsync);
        await Step("mockup", true, MockupAsync);
        await Step("window.settings", true, SettingsAsync);
        await Step("window.pin", true, PinAsync);
        await Step("window.welcome", true, WelcomeAsync);
        await Step("window.translate", true, TranslateWindowAsync);
        await Step("qr", true, QrAsync);
        await Step("paste.stack", true, PasteStackAsync);
        await Step("link", true, LinkAsync);

        var json = JsonSerializer.Serialize(new
        {
            version = AppInfo.Version,
            os = Environment.OSVersion.VersionString,
            session = services.Capabilities.SummaryLabel,
            ocrAvailable = LinuxOcrEngine.IsAvailable,
            videoRecorderAvailable = LinuxMediaRecorder.CanRecordVideo,
            checks,
        }, new JsonSerializerOptions { WriteIndented = true });

        File.WriteAllText(Path.Combine(outDir, "results.json"), json);
        foreach (var c in checks)
            Console.WriteLine($"{(c.Ok ? "PASS" : c.Critical ? "FAIL" : "WARN")} {c.Name}: {c.Detail}");

        return checks.Any(c => c.Critical && !c.Ok) ? 1 : 0;
    }

    private async Task Step(string name, bool critical, Func<Task<string>> body)
    {
        Console.WriteLine($"[selftest] -> {name}");
        Console.Out.Flush();
        try
        {
            var detail = await body();
            checks.Add(new Check(name, true, critical, detail));
            Console.WriteLine($"[selftest] ok {name}: {detail}");
            Console.Out.Flush();
        }
        catch (Exception e)
        {
            Log.Error($"Self-test {name} failed", e);
            checks.Add(new Check(name, false, critical, e.Message));
            Console.WriteLine($"[selftest] err {name}: {e.Message}");
            Console.Out.Flush();
        }
    }

    private Task<string> ClipboardIngestAsync()
    {
        using var sampleBmp = ImageCodec.CreateDiagnosticBitmap(320, 200, "Clipboard Image");
        var png = ImageCodec.Encode(sampleBmp, ImageFormat.Png);
        var sampleFile = Path.Combine(outDir, "sample.txt");
        File.WriteAllText(sampleFile, "Rockshot Linux self-test file");

        (ClipboardSnapshot Snap, ClipKind Expected)[] cases =
        [
            (new ClipboardSnapshot { PlainText = "Rockshot Linux plain text" }, ClipKind.Text),
            (new ClipboardSnapshot { PlainText = "https://github.com/joeseesun/rockshot-linux" }, ClipKind.Link),
            (new ClipboardSnapshot { PlainText = "public static int Main(string[] args)\n{\n    return 0;\n}", SourceAppId = "kitty" }, ClipKind.Code),
            (new ClipboardSnapshot { PlainText = "#2563EB" }, ClipKind.Color),
            (new ClipboardSnapshot { ImagePng = png, ImageWidth = 320, ImageHeight = 200, Representations = [new("PNG", png)] }, ClipKind.Image),
            (new ClipboardSnapshot { FilePaths = [sampleFile] }, ClipKind.File),
        ];

        foreach (var (snap, expected) in cases)
        {
            var rec = services.Library.Ingest(snap) ?? throw new InvalidOperationException($"ingest returned null for {expected}");
            if (rec.Kind != expected) throw new InvalidOperationException($"expected {expected}, got {rec.Kind}");
        }
        return Task.FromResult($"{services.Store.AllClips().Count} clips ingested");
    }

    private async Task<string> CaptureAsync()
    {
        var shots = await controller.Capture.FullscreenAsync();
        if (shots.Count == 0) throw new InvalidOperationException("no monitor captured");
        foreach (var shot in shots)
        {
            controller.PostCapture.Handle(shot);
            shot.Image.Dispose();
        }
        await Idle(300);
        var exported = Directory.GetFiles(Path.Combine(outDir, "exports"));
        if (exported.Length < shots.Count) throw new InvalidOperationException($"saved {exported.Length} of {shots.Count}");
        if (controller.QuickAccess.Cards.Count == 0) throw new InvalidOperationException("no quick access card");
        SaveWindow(controller.QuickAccess.Cards[0], "quick-access");
        controller.QuickAccess.CloseAll();
        return $"{shots.Count} shot(s), {exported.Length} exported";
    }

    private async Task<string> PanelAsync()
    {
        controller.Panel.ShowPanel();
        await Idle(400);
        SaveWindow(controller.Panel, "panel");
        controller.Panel.Hide();
        return $"{controller.Panel.VisibleCount} items rendered";
    }

    private async Task<string> SlashSearchAsync()
    {
        controller.Panel.ShowPanel();
        controller.Panel.SetSearchForTest("/code");
        await Idle(200);
        var codeCount = controller.Panel.VisibleCount;
        controller.Panel.SetSearchForTest("/color");
        await Idle(200);
        var colorCount = controller.Panel.VisibleCount;
        controller.Panel.SetSearchForTest("");
        controller.Panel.Hide();
        if (codeCount < 1 || colorCount < 1)
            throw new InvalidOperationException($"slash filter failed: /code={codeCount}, /color={colorCount}");
        return $"/code={codeCount}, /color={colorCount}";
    }

    private async Task<string> AnnotateAsync()
    {
        using var bmp = ImageCodec.CreateDiagnosticBitmap(900, 560, "Rockshot Linux Annotate");
        var w = AnnotateWindow.Open(bmp, null);
        var doc = w.Document;
        doc.Commit(() =>
        {
            doc.Background = new BackgroundStyle(Enabled: true, GradientIndex: 1, Padding: 40, CornerRadius: 14, ShadowBlur: 24, WindowChrome: true);
            doc.Items.Add(new BoxAnnotation { Kind = BoxKind.Rectangle, Rect = new SKRect(80, 80, 340, 220), Color = new(0xEF, 0x44, 0x44) });
            doc.Items.Add(new LineAnnotation { A = new(420, 380), B = new(560, 260), Arrow = true, Curve = ArrowCurve.Left, Color = new(0x3B, 0x82, 0xF6) });
            doc.Items.Add(new CounterAnnotation { Center = new(640, 140), Number = 1, Color = new(0xEF, 0x44, 0x44) });
            doc.Items.Add(new TextAnnotation { Origin = new(400, 400), Text = "Rockshot Linux 标注 · 霞鹜文楷", FontId = "lxgw", Color = new(0x25, 0x63, 0xEB) });
            doc.Items.Add(new BoxAnnotation { Kind = BoxKind.Blur, Redact = RedactStyle.Skeleton, Rect = new SKRect(600, 360, 810, 480) });
        });
        w.RefreshForTest();
        await Idle(350);
        SaveWindow(w, "annotate");
        using var exported = w.RenderExport();
        ImageCodec.Save(exported, Path.Combine(outDir, "annotate-export.png"), ImageFormat.Png);
        w.MarkClean();
        w.Close();
        return $"{doc.Items.Count} annotations, export {exported.Width}×{exported.Height}";
    }

    private async Task<string> AnnotateExtrasAsync()
    {
        using var bmp = ImageCodec.CreateDiagnosticBitmap(900, 560, "Annotate Extras");
        var w = AnnotateWindow.Open(bmp, null, AnnotateTool.Measure);
        var doc = w.Document;
        doc.Commit(() =>
        {
            doc.Items.Add(new BoxAnnotation { Kind = BoxKind.Blur, Redact = RedactStyle.Mosaic, Rect = new SKRect(360, 250, 460, 340) });
            doc.Items.Add(new MagnifierAnnotation { Source = new(420, 295), Lens = new(180, 170), Color = SKColors.White });
            doc.Items.Add(new StampAnnotation { Sticker = "zhHighlight", Center = new(620, 120) });
            doc.Items.Add(new StampAnnotation { Sticker = "approved", Center = new(620, 200) });
            doc.Items.Add(new MeasureAnnotation { A = new(80, 470), B = new(520, 470), Color = new(0x3B, 0x82, 0xF6) });
            doc.Items.Add(new WatermarkAnnotation { Text = "Rockshot Linux", Style = WatermarkStyle.Tiled, Area = new SKRect(0, 0, 900, 560), Color = SKColors.Black });
        });
        await Idle(300);
        using var exported = w.RenderExport();
        ImageCodec.Save(exported, Path.Combine(outDir, "annotate-extras-export.png"), ImageFormat.Png);
        w.MarkClean();
        w.Close();
        return $"{doc.Items.Count} extras exported";
    }

    private async Task<string> AdjustAsync()
    {
        using var bmp = ImageCodec.CreateDiagnosticBitmap(600, 360, "Image Adjust");
        var w = AnnotateWindow.Open(bmp, null);
        w.ApplyAdjustmentsForTest(new ImageAdjustments(Brightness: 10, Contrast: 18, Saturation: 20, Preset: FilterPreset.Vivid));
        await Idle(200);
        using var exported = w.RenderExport();
        ImageCodec.Save(exported, Path.Combine(outDir, "adjust-export.png"), ImageFormat.Png);
        w.Close();
        return $"{exported.Width}×{exported.Height}";
    }

    private async Task<string> ComposerAsync()
    {
        using var a = ImageCodec.CreateDiagnosticBitmap(640, 420, "Before");
        using var b = ImageCodec.CreateDiagnosticBitmap(640, 420, "After");
        var w = ComposerWindow.Open(ComposerMode.Bento, []);
        w.AddImages([a, b]);
        await Idle(300);
        SaveWindow(w, "composer");
        using var bento = w.RenderPreviewBitmap();
        ImageCodec.Save(bento, Path.Combine(outDir, "composer-bento.png"), ImageFormat.Png);
        w.Close();

        using var tall = ImageCodec.CreateDiagnosticBitmap(600, 1800, "Long Image");
        var slices = ComposerRenderer.SliceLongImage(tall, Rockshot.Core.Composer.SliceAspect.Portrait3x4);
        foreach (var s in slices) s.Dispose();
        return $"bento {bento.Width}×{bento.Height}, {slices.Count} slices";
    }

    private async Task<string> MockupAsync()
    {
        using var bmp = ImageCodec.CreateDiagnosticBitmap(760, 480, "3D Mockup");
        var w = MockupWindow.Open(bmp);
        await Idle(250);
        using var rendered = w.RenderCurrent();
        ImageCodec.Save(rendered, Path.Combine(outDir, "mockup-export.png"), ImageFormat.Png);
        w.Close();
        return $"{rendered.Width}×{rendered.Height}";
    }

    private async Task<string> SettingsAsync()
    {
        SettingsWindow.ShowSingle(services);
        var w = SettingsWindow.Instance ?? throw new InvalidOperationException("settings did not open");
        foreach (var page in new[] { "general", "capture", "quickAccess", "clipboard", "shortcuts", "translate", "about" })
        {
            w.Navigate(page);
            await Idle(220);
            SaveWindow(w, $"settings-{page}");
        }
        w.Close();
        return "7 pages rendered";
    }

    private async Task<string> PinAsync()
    {
        using var bmp = ImageCodec.CreateDiagnosticBitmap(420, 260, "Super Pin");
        var w = PinWindow.Open(bmp);
        w.ToggleBeautify();
        await Idle(250);
        SaveWindow(w, "pin");
        w.Close();

        PinShelfManager.Shared.Add(bmp.Copy());
        await Idle(200);
        var count = PinShelfManager.Shared.Count;
        PinShelfManager.Shared.Shutdown();
        return $"pin rendered, shelf count={count}";
    }

    private async Task<string> WelcomeAsync()
    {
        var w = new WelcomeWindow(services.Config, services.Capabilities, () => { });
        w.Show();
        await Idle(250);
        SaveWindow(w, "welcome");
        w.Close();
        return "rendered";
    }

    private async Task<string> TranslateWindowAsync()
    {
        var card = new TranslationCard(
            "Screenshot translation works seamlessly on Linux.",
            services.Config.Translate,
            _ => { },
            resnipAsync: null,
            openSettings: () => { },
            autoStart: false);
        card.Show();
        card.ShowResult("截图翻译已在 Linux 上流畅运行。", "free:google");
        await Idle(250);
        SaveWindow(card, "translate");
        card.Close();
        return "Bob-style card rendered";
    }

    private Task<string> QrAsync()
    {
        const string payload = "https://blog.qiaomu.ai/rockshot-linux";
        using var qr = LinuxOcrEngine.GenerateQr(payload, 260);
        var decoded = LinuxOcrEngine.DecodeQr(qr);
        if (decoded != payload) throw new InvalidOperationException($"QR mismatch: {decoded}");
        return Task.FromResult(decoded);
    }

    private Task<string> PasteStackAsync()
    {
        var items = services.Library.QueryFeed(FeedCategory.Text).Take(2).ToList();
        if (items.Count == 0) throw new InvalidOperationException("no text item for paste stack");
        controller.PasteQueue.Enqueue(items[0]);
        var count = controller.PasteQueue.Count;
        controller.PasteQueue.Clear();
        return Task.FromResult($"enqueued={count}");
    }

    private async Task<string> LinkAsync()
    {
        var dir = Path.Combine(outDir, "xdg-apps");
        var desktop = LinuxSystemIntegration.EnsureUrlProtocol("/usr/bin/rockshot", dir);
        if (!File.Exists(desktop)) throw new InvalidOperationException("desktop entry not written");
        controller.HandleExternalArgs(["rockshot://settings/about"]);
        await Idle(250);
        var w = SettingsWindow.Instance ?? throw new InvalidOperationException("deep link did not open settings");
        w.Close();
        LinuxSystemIntegration.RemoveUrlProtocol(dir);
        return "rockshot:// routed";
    }

    private void SaveWindow(Window w, string name) =>
        SkiaAvaloniaBridge.SaveControlPng(w, Path.Combine(outDir, $"{name}.png"));

    private static Task Idle(int ms) => Task.Delay(ms);
}
