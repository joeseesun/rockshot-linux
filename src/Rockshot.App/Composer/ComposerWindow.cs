/**
 * [INPUT]: 依赖 SkiaSharp、Rockshot.Core.Composer（StitchLayout/BentoLayout/SmartSlicer）、Annotate/AnnotateRenderer、Clipboard/ClipLibrary、Theme/Palette & UiKit
 * [OUTPUT]: ComposerMode、ComposerRenderer（SkiaSharp 拼图/前后对比/Bento/步骤流/长图智能切片渲染器）、ComposerWindow（含剪贴板选图器）
 * [POS]: 拼图对比与长图切片工作室。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Rockshot.App.Annotate;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Composer;
using Rockshot.Core.Config;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Composer;

internal enum ComposerMode { Stitch, Bento, Slicer }

internal static class ComposerRenderer
{
    public static SKBitmap RenderStitch(IReadOnlyList<SKBitmap> images, StitchDirection dir, double gap = 24, int gradIndex = 1)
    {
        if (images.Count == 0) return ImageCodec.CreateDiagnosticBitmap(800, 480, "Add images to stitch");
        var sizes = images.Select(i => ((double)i.Width, (double)i.Height)).ToList();
        var (_, rects, w, h) = StitchLayout.Layout(sizes, dir, gap);
        var pad = 32;
        var outW = Math.Max(64, (int)Math.Ceiling(w) + pad * 2);
        var outH = Math.Max(64, (int)Math.Ceiling(h) + pad * 2);
        var bmp = new SKBitmap(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);

        DrawBackdrop(canvas, outW, outH, gradIndex);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        for (var i = 0; i < images.Count && i < rects.Count; i++)
        {
            var r = new SKRect((float)(rects[i].X + pad), (float)(rects[i].Y + pad), (float)(rects[i].Right + pad), (float)(rects[i].Bottom + pad));
            using var rr = new SKRoundRect(r, 12);
            canvas.Save();
            canvas.ClipRoundRect(rr, antialias: true);
            canvas.DrawBitmap(images[i], r, paint);
            canvas.Restore();
        }
        return bmp;
    }

    public static SKBitmap RenderBento(IReadOnlyList<SKBitmap> images, BentoKind kind, BentoStyle? style = null, int gradIndex = 1)
    {
        if (images.Count < 2) return RenderStitch(images, StitchDirection.Smart, 24, gradIndex);
        style ??= new BentoStyle(CanvasWidth: 1600);
        if (!BentoLayout.Supports(kind, images.Count))
            kind = BentoLayout.Recommended(images.Count);
        var sizes = images.Select(i => ((double)i.Width, (double)i.Height)).ToList();
        var plan = BentoLayout.Layout(kind, sizes, style);
        if (plan is null) return RenderStitch(images, StitchDirection.Smart, 24, gradIndex);

        var outW = Math.Max(64, (int)Math.Ceiling(plan.Width));
        var outH = Math.Max(64, (int)Math.Ceiling(plan.Height));
        var bmp = new SKBitmap(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);

        DrawBackdrop(canvas, outW, outH, gradIndex);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        foreach (var cell in plan.Cells)
        {
            if (cell.ImageIndex < 0 || cell.ImageIndex >= images.Count) continue;
            var img = images[cell.ImageIndex];
            var dst = new SKRect((float)cell.Clip.X, (float)cell.Clip.Y, (float)cell.Clip.Right, (float)cell.Clip.Bottom);
            using var rr = new SKRoundRect(dst, (float)plan.CornerRadius);

            canvas.Save();
            canvas.ClipRoundRect(rr, antialias: true);
            DrawCover(canvas, img, dst, paint);
            canvas.Restore();

            if (!string.IsNullOrEmpty(cell.Badge))
                DrawBadge(canvas, cell.Badge, dst.Left + 16, dst.Top + 16);
        }
        return bmp;
    }

    public static IReadOnlyList<SKBitmap> SliceLongImage(SKBitmap source, SliceAspect aspect)
    {
        var luma = new byte[source.Width * source.Height];
        var px = source.Pixels;
        for (var i = 0; i < px.Length; i++)
            luma[i] = (byte)((px[i].Red * 77 + px[i].Green * 150 + px[i].Blue * 29) >> 8);
        var energy = SmartSlicer.RowEnergy(luma, source.Width, source.Height);
        var plan = SmartSlicer.Plan(energy, source.Width, aspect);
        var list = new List<SKBitmap>();
        foreach (var (start, end) in plan.Ranges)
        {
            if (end - start >= 16)
                list.Add(ImageCodec.Crop(source, new SKRectI(0, start, source.Width, end)));
        }
        return list;
    }

    private static void DrawBackdrop(SKCanvas canvas, int w, int h, int gradIndex)
    {
        var g = AnnotateRenderer.Gradients[Math.Clamp(gradIndex, 0, AnnotateRenderer.Gradients.Length - 1)];
        using var p = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h), g.Stops, SKShaderTileMode.Clamp),
        };
        canvas.DrawRect(0, 0, w, h, p);
    }

    private static void DrawCover(SKCanvas canvas, SKBitmap img, SKRect dst, SKPaint paint)
    {
        var srcAspect = (float)img.Width / Math.Max(1, img.Height);
        var dstAspect = dst.Width / Math.Max(1f, dst.Height);
        SKRect src;
        if (srcAspect > dstAspect)
        {
            var cw = img.Height * dstAspect;
            src = new SKRect((img.Width - cw) / 2f, 0, (img.Width + cw) / 2f, img.Height);
        }
        else
        {
            var ch = img.Width / dstAspect;
            src = new SKRect(0, (img.Height - ch) / 2f, img.Width, (img.Height + ch) / 2f);
        }
        canvas.DrawBitmap(img, src, dst, paint);
    }

    private static void DrawBadge(SKCanvas canvas, string text, float x, float y)
    {
        using var tp = new SKPaint
        {
            Color = SKColors.White,
            TextSize = 24f,
            Typeface = FontRegistry.Resolve("noto-sans", bold: true),
            FakeBoldText = true,
            IsAntialias = true,
        };
        var w = tp.MeasureText(text) + 28f;
        var rect = new SKRect(x, y, x + w, y + 40f);
        using var bg = new SKPaint { Color = new SKColor(15, 23, 42, 210), IsAntialias = true };
        canvas.DrawRoundRect(new SKRoundRect(rect, 99), bg);
        canvas.DrawText(text, x + 14f, y + 28f, tp);
    }
}

internal sealed class ComposerWindow : Window
{
    public static ClipLibrary? Library { get; set; }

    private readonly List<SKBitmap> images = [];
    private readonly Image preview = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock info = new() { FontSize = 12, Foreground = Palette.BTextMuted, VerticalAlignment = VerticalAlignment.Center };
    private ComposerMode mode;
    private StitchDirection stitchDir = StitchDirection.Smart;
    private BentoKind bentoKind = BentoKind.BeforeAfterSideBySide;
    private SliceAspect sliceAspect = SliceAspect.Portrait3x4;
    private int gradIndex = 1;

    public ComposerWindow(ComposerMode initialMode, IEnumerable<string> files)
    {
        mode = initialMode;
        Title = "Rockshot Composer Studio";
        Width = 1040;
        Height = 700;
        Background = Palette.BWindowBg;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        foreach (var f in files.Where(File.Exists))
        {
            try { images.Add(ImageCodec.Load(f)); } catch { }
        }

        var topBar = new WrapPanel { Margin = new Thickness(12, 8) };
        void AddBtn(string label, Action act, bool primary = false)
        {
            var b = UiKit.ActionButton(label, act, primary, height: 28);
            b.Margin = new Thickness(0, 0, 6, 6);
            topBar.Children.Add(b);
        }

        AddBtn("Stitch", () => { mode = ComposerMode.Stitch; Refresh(); });
        AddBtn("Bento / Compare", () => { mode = ComposerMode.Bento; Refresh(); });
        AddBtn("Long-Image Slicer", () => { mode = ComposerMode.Slicer; Refresh(); });
        AddBtn("+ From Clipboard", AddFromClipboard);
        AddBtn("Next Backdrop", () => { gradIndex = (gradIndex + 1) % AnnotateRenderer.Gradients.Length; Refresh(); });
        AddBtn("Copy Result", CopyResult, primary: true);
        AddBtn("Send to Annotate", () => AnnotateWindow.Open(RenderPreviewBitmap(), null));

        var bottomBar = new Border
        {
            Padding = new Thickness(14, 8),
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = info,
        };

        var dock = new DockPanel();
        DockPanel.SetDock(topBar, Dock.Top);
        DockPanel.SetDock(bottomBar, Dock.Bottom);
        dock.Children.Add(topBar);
        dock.Children.Add(bottomBar);
        dock.Children.Add(new Border { Padding = new Thickness(16), Child = preview });
        Content = dock;

        Closed += (_, _) =>
        {
            SkiaAvaloniaBridge.ReplaceSource(preview, null);
            foreach (var img in images) img.Dispose();
            images.Clear();
        };
        Refresh();
    }

    public static ComposerWindow Open(ComposerMode mode, IEnumerable<string> files)
    {
        var w = new ComposerWindow(mode, files);
        w.Show();
        return w;
    }

    public void AddImages(IEnumerable<SKBitmap> bitmaps)
    {
        foreach (var b in bitmaps) images.Add(b.Copy());
        Refresh();
    }

    public SKBitmap RenderPreviewBitmap()
    {
        if (images.Count == 0) return ImageCodec.CreateDiagnosticBitmap(900, 540, $"Composer ({mode}) — Add images");
        return mode switch
        {
            ComposerMode.Stitch => ComposerRenderer.RenderStitch(images, stitchDir, 24, gradIndex),
            ComposerMode.Bento => ComposerRenderer.RenderBento(images, bentoKind, gradIndex: gradIndex),
            ComposerMode.Slicer => ComposerRenderer.SliceLongImage(images[0], sliceAspect).FirstOrDefault() ?? images[0].Copy(),
            _ => images[0].Copy(),
        };
    }

    private void AddFromClipboard()
    {
        if (Library is null) return;
        foreach (var item in Library.RecentImages(4))
        {
            var bmp = Library.LoadImage(item);
            if (bmp is not null) images.Add(bmp);
        }
        Refresh();
    }

    private void CopyResult()
    {
        using var bmp = RenderPreviewBitmap();
        AnnotateWindow.CopyBitmap?.Invoke(bmp);
        info.Text = $"Copied {bmp.Width}×{bmp.Height} to clipboard";
    }

    private void Refresh()
    {
        using var bmp = RenderPreviewBitmap();
        SkiaAvaloniaBridge.ReplaceSource(preview, SkiaAvaloniaBridge.ToAvaloniaBitmap(bmp));
        var sliceNote = mode == ComposerMode.Slicer && images.Count > 0
            ? $" · {ComposerRenderer.SliceLongImage(images[0], sliceAspect).Count} slices ({sliceAspect.Label()})"
            : "";
        info.Text = $"Mode: {mode} · {images.Count} source image(s) · output {bmp.Width}×{bmp.Height}{sliceNote}";
    }
}
