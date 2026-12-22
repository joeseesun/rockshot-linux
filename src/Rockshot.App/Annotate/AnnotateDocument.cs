/**
 * [INPUT]: 依赖 SkiaSharp、Rockshot.Core.Annotate、Rockshot.Core.Media.ImageAdjustments
 * [OUTPUT]: AnnotateTool、AnnotationItem 多态模型（Box/Line/Stroke/Text/Counter/Magnifier/Stamp/Measure/Watermark/Patch）、BackgroundStyle、AnnotateDocument（含撤销/重做栈）
 * [POS]: 标注编辑器的唯一状态与文档模型，与渲染（AnnotateRenderer）和交互（AnnotateWindow）解耦。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Annotate;
using Rockshot.Core.Media;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Annotate;

internal enum AnnotateTool
{
    Select,
    Rectangle,
    FilledRectangle,
    Ellipse,
    Arrow,
    Line,
    Pen,
    Highlighter,
    Text,
    Counter,
    Blur,
    Spotlight,
    Crop,
    Magnifier,
    Measure,
    Stamp,
    Watermark,
    InPlaceText,
}

internal enum BoxKind { Rectangle, FilledRectangle, Ellipse, Blur, Spotlight }
internal enum RedactStyle { Mosaic, Blur, Skeleton, Solid }
internal enum StrokePattern { Solid, Dashed, Dotted }
internal enum ArrowCurve { Straight, Left, Right }
internal enum ArrowStyle { Classic, Tapered }

internal abstract class AnnotationItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public SKColor Color { get; set; } = new(0xEF, 0x44, 0x44);
    public float StrokeWidth { get; set; } = 3f;
    public abstract AnnotationItem Clone();
    public abstract void Offset(float dx, float dy);
    public abstract SKRect Bounds();
}

internal sealed class BoxAnnotation : AnnotationItem
{
    public BoxKind Kind { get; set; } = BoxKind.Rectangle;
    public SKRect Rect { get; set; }
    public StrokePattern Pattern { get; set; } = StrokePattern.Solid;
    public RedactStyle Redact { get; set; } = RedactStyle.Mosaic;
    public float CornerRadius { get; set; } = 6f;
    public int BlurIntensity { get; set; } = 10;
    public float SpotlightOpacity { get; set; } = 0.57f;

    public override AnnotationItem Clone() => new BoxAnnotation
    {
        Id = Id, Color = Color, StrokeWidth = StrokeWidth, Kind = Kind, Rect = Rect, Pattern = Pattern, Redact = Redact,
        CornerRadius = CornerRadius, BlurIntensity = BlurIntensity, SpotlightOpacity = SpotlightOpacity,
    };
    public override void Offset(float dx, float dy) => Rect = SKRect.Create(Rect.Left + dx, Rect.Top + dy, Rect.Width, Rect.Height);
    public override SKRect Bounds() => Rect;
}

internal sealed class LineAnnotation : AnnotationItem
{
    public SKPoint A { get; set; }
    public SKPoint B { get; set; }
    public bool Arrow { get; set; }
    public ArrowCurve Curve { get; set; } = ArrowCurve.Straight;
    public ArrowStyle Style { get; set; } = ArrowStyle.Classic;
    public StrokePattern Pattern { get; set; } = StrokePattern.Solid;
    public bool ContrastHalo { get; set; } = true;

    public override AnnotationItem Clone() => new LineAnnotation
    {
        Id = Id, Color = Color, StrokeWidth = StrokeWidth, A = A, B = B, Arrow = Arrow, Curve = Curve, Style = Style, Pattern = Pattern, ContrastHalo = ContrastHalo,
    };
    public override void Offset(float dx, float dy) { A = new(A.X + dx, A.Y + dy); B = new(B.X + dx, B.Y + dy); }
    public override SKRect Bounds() => new(Math.Min(A.X, B.X), Math.Min(A.Y, B.Y), Math.Max(A.X, B.X), Math.Max(A.Y, B.Y));
}

internal sealed class StrokeAnnotation : AnnotationItem
{
    public List<SKPoint> Points { get; set; } = [];
    public bool Highlighter { get; set; }

    public override AnnotationItem Clone() => new StrokeAnnotation
    {
        Id = Id, Color = Color, StrokeWidth = StrokeWidth, Points = [.. Points], Highlighter = Highlighter,
    };
    public override void Offset(float dx, float dy)
    {
        for (var i = 0; i < Points.Count; i++) Points[i] = new(Points[i].X + dx, Points[i].Y + dy);
    }
    public override SKRect Bounds()
    {
        if (Points.Count == 0) return SKRect.Empty;
        return new SKRect(Points.Min(p => p.X), Points.Min(p => p.Y), Points.Max(p => p.X), Points.Max(p => p.Y));
    }
}

internal sealed class TextAnnotation : AnnotationItem
{
    public SKPoint Origin { get; set; }
    public string Text { get; set; } = "";
    public string FontId { get; set; } = "lxgw";
    public float FontSize { get; set; } = 22f;
    public bool Bold { get; set; }
    public bool PillBackground { get; set; } = true;
    public float? MaxWidth { get; set; }
    public float? MinHeight { get; set; }

    public override AnnotationItem Clone() => new TextAnnotation
    {
        Id = Id, Color = Color, StrokeWidth = StrokeWidth, Origin = Origin, Text = Text, FontId = FontId, FontSize = FontSize, Bold = Bold, PillBackground = PillBackground, MaxWidth = MaxWidth, MinHeight = MinHeight,
    };
    public override void Offset(float dx, float dy) => Origin = new(Origin.X + dx, Origin.Y + dy);
    public override SKRect Bounds() => AnnotateTextHandles.Measure(this).Bounds;
}

internal sealed class CounterAnnotation : AnnotationItem
{
    public SKPoint Center { get; set; }
    public SKPoint? PointerTip { get; set; }
    public int Number { get; set; } = 1;
    public float Radius { get; set; } = 16f;

    public override AnnotationItem Clone() => new CounterAnnotation
    {
        Id = Id, Color = Color, StrokeWidth = StrokeWidth, Center = Center, PointerTip = PointerTip, Number = Number, Radius = Radius,
    };
    public override void Offset(float dx, float dy)
    {
        Center = new(Center.X + dx, Center.Y + dy);
        if (PointerTip is { } p) PointerTip = new(p.X + dx, p.Y + dy);
    }
    public override SKRect Bounds() => new(Center.X - Radius, Center.Y - Radius, Center.X + Radius, Center.Y + Radius);
}

internal sealed class MagnifierAnnotation : AnnotationItem
{
    public SKPoint Source { get; set; }
    public SKPoint Lens { get; set; }
    public float Radius { get; set; } = 56f;
    public float Zoom { get; set; } = 2.5f;

    public override AnnotationItem Clone() => new MagnifierAnnotation
    {
        Id = Id, Color = Color, StrokeWidth = StrokeWidth, Source = Source, Lens = Lens, Radius = Radius, Zoom = Zoom,
    };
    public override void Offset(float dx, float dy)
    {
        Source = new(Source.X + dx, Source.Y + dy);
        Lens = new(Lens.X + dx, Lens.Y + dy);
    }
    public override SKRect Bounds() => new(Lens.X - Radius, Lens.Y - Radius, Lens.X + Radius, Lens.Y + Radius);
}

internal sealed class StampAnnotation : AnnotationItem
{
    public string Sticker { get; set; } = "approved";
    public SKPoint Center { get; set; }
    public float Scale { get; set; } = 1.0f;

    public override AnnotationItem Clone() => new StampAnnotation
    {
        Id = Id, Color = Color, StrokeWidth = StrokeWidth, Sticker = Sticker, Center = Center, Scale = Scale,
    };
    public override void Offset(float dx, float dy) => Center = new(Center.X + dx, Center.Y + dy);
    public override SKRect Bounds() => new(Center.X - 64 * Scale, Center.Y - 24 * Scale, Center.X + 64 * Scale, Center.Y + 24 * Scale);
}

internal sealed class MeasureAnnotation : AnnotationItem
{
    public SKPoint A { get; set; }
    public SKPoint B { get; set; }

    public override AnnotationItem Clone() => new MeasureAnnotation
    {
        Id = Id, Color = Color, StrokeWidth = StrokeWidth, A = A, B = B,
    };
    public override void Offset(float dx, float dy) { A = new(A.X + dx, A.Y + dy); B = new(B.X + dx, B.Y + dy); }
    public override SKRect Bounds() => new(Math.Min(A.X, B.X), Math.Min(A.Y, B.Y), Math.Max(A.X, B.X), Math.Max(A.Y, B.Y));
}

internal sealed class WatermarkAnnotation : AnnotationItem
{
    public string Text { get; set; } = "Rockshot";
    public WatermarkStyle Style { get; set; } = WatermarkStyle.Tiled;
    public SKRect Area { get; set; }
    public float Opacity { get; set; } = 0.22f;

    public override AnnotationItem Clone() => new WatermarkAnnotation
    {
        Id = Id, Color = Color, StrokeWidth = StrokeWidth, Text = Text, Style = Style, Area = Area, Opacity = Opacity,
    };
    public override void Offset(float dx, float dy) => Area = SKRect.Create(Area.Left + dx, Area.Top + dy, Area.Width, Area.Height);
    public override SKRect Bounds() => Area;
}

internal sealed class PatchAnnotation : AnnotationItem
{
    public SKRect Rect { get; set; }
    public SKBitmap PatchPixels { get; set; } = new(1, 1);
    public string ReplacementText { get; set; } = "";
    public SKColor TextColor { get; set; } = SKColors.Black;
    public float FontSize { get; set; } = 18f;
    public string FontId { get; set; } = "lxgw";

    public override AnnotationItem Clone() => new PatchAnnotation
    {
        Id = Id, Color = Color, StrokeWidth = StrokeWidth, Rect = Rect, PatchPixels = PatchPixels.Copy(),
        ReplacementText = ReplacementText, TextColor = TextColor, FontSize = FontSize, FontId = FontId,
    };
    public override void Offset(float dx, float dy) => Rect = SKRect.Create(Rect.Left + dx, Rect.Top + dy, Rect.Width, Rect.Height);
    public override SKRect Bounds() => Rect;
}

internal sealed record BackgroundStyle(
    bool Enabled = false,
    int GradientIndex = 1,
    int Padding = 48,
    int CornerRadius = 16,
    int ShadowBlur = 28,
    bool WindowChrome = false,
    BackdropSourceKind SourceKind = BackdropSourceKind.Gradient,
    BackdropPatternKind Pattern = BackdropPatternKind.Dots,
    BackdropLightingKind Lighting = BackdropLightingKind.None,
    string SolidHex = "#1E293B",
    string? WallpaperPath = null,
    WallpaperFitMode WallpaperFit = WallpaperFitMode.Fill,
    float WallpaperBlur = 0f,
    float WallpaperDim = 0f,
    BackdropAspectRatio AspectRatio = BackdropAspectRatio.Auto,
    int Inset = 0,
    bool AmbientShadow = false);

internal sealed class AnnotateDocument
{
    internal sealed record Snapshot(
        SKBitmap BaseImage,
        List<AnnotationItem> Items,
        SKRectI? Crop,
        BackgroundStyle Background,
        ImageAdjustments Adjustments);

    private readonly Stack<Snapshot> undo = new();
    private readonly Stack<Snapshot> redo = new();

    public SKBitmap BaseImage { get; set; }
    public List<AnnotationItem> Items { get; private set; } = [];
    public SKRectI? CropRect { get; set; }
    public BackgroundStyle Background { get; set; } = new();
    public ImageAdjustments Adjustments { get; set; } = ImageAdjustments.Identity;
    public bool Dirty { get; set; }

    public AnnotateDocument(SKBitmap baseImage) => BaseImage = baseImage.Copy();

    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;

    public SKRectI ImageBounds => CropRect is { Width: > 4, Height: > 4 } cr
        ? cr
        : new SKRectI(0, 0, BaseImage.Width, BaseImage.Height);

    public BackdropLayout ComputeBackdropLayout()
    {
        var bounds = ImageBounds;
        if (!Background.Enabled)
        {
            return BackdropStudioMath.ComputeLayout(
                bounds.Width, bounds.Height, enabled: false, 0, 0, 0, false, BackdropAspectRatio.Auto);
        }

        var hasSolid = Background.Inset > 0 && HasSolidOuterEdges(bounds);
        return BackdropStudioMath.ComputeLayout(
            bounds.Width,
            bounds.Height,
            enabled: true,
            padding: Background.Padding,
            cornerRadius: Background.CornerRadius,
            inset: Background.Inset,
            hasWindowChrome: Background.WindowChrome,
            aspectRatio: Background.AspectRatio,
            hasSolidEdges: hasSolid);
    }

    public bool HasSolidOuterEdges(SKRectI bounds) =>
        SampleOuterEdges(bounds).HasSolidEdges;

    public (bool HasSolidEdges, SKColor EdgeColor) SampleOuterEdges(SKRectI bounds)
    {
        var x = Math.Clamp(bounds.Left, 0, Math.Max(0, BaseImage.Width - 1));
        var y = Math.Clamp(bounds.Top, 0, Math.Max(0, BaseImage.Height - 1));
        var w = Math.Clamp(bounds.Width, 0, BaseImage.Width - x);
        var h = Math.Clamp(bounds.Height, 0, BaseImage.Height - y);
        if (w < 4 || h < 4) return (false, new SKColor(0x1E, 0x24, 0x30));

        using var cropped = ImageCodec.Crop(BaseImage, new SKRectI(x, y, x + w, y + h));
        var bytes = cropped.GetPixelSpan();
        var solid = BackdropStudioMath.HasSolidOuterEdges(bytes, cropped.Width, cropped.Height);
        var (r, g, b) = BackdropStudioMath.SampleEdgeColor(bytes, cropped.Width, cropped.Height);
        return (solid, new SKColor(r, g, b));
    }

    public int NextCounterNumber() =>
        Items.OfType<CounterAnnotation>().Select(c => c.Number).DefaultIfEmpty(0).Max() + 1;

    public void Commit(Action mutate)
    {
        undo.Push(Capture());
        redo.Clear();
        mutate();
        Dirty = true;
    }

    internal Snapshot CaptureSnapshot() => Capture();

    internal void PushUndoSnapshot(Snapshot snapshot)
    {
        undo.Push(snapshot);
        redo.Clear();
        Dirty = true;
    }

    public bool Undo()
    {
        if (undo.Count == 0) return false;
        redo.Push(Capture());
        Restore(undo.Pop());
        Dirty = true;
        return true;
    }

    public bool Redo()
    {
        if (redo.Count == 0) return false;
        undo.Push(Capture());
        Restore(redo.Pop());
        Dirty = true;
        return true;
    }

    public void Rotate90(bool clockwise)
    {
        Commit(() =>
        {
            var src = BaseImage;
            var dst = new SKBitmap(src.Height, src.Width, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(dst);
            if (clockwise)
            {
                canvas.Translate(dst.Width, 0);
                canvas.RotateDegrees(90);
            }
            else
            {
                canvas.Translate(0, dst.Height);
                canvas.RotateDegrees(-90);
            }
            canvas.DrawBitmap(src, 0, 0);
            BaseImage = dst;
            CropRect = null;
        });
    }

    public void Flip(bool horizontal)
    {
        Commit(() =>
        {
            var src = BaseImage;
            var dst = new SKBitmap(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(dst);
            if (horizontal)
            {
                canvas.Translate(dst.Width, 0);
                canvas.Scale(-1, 1);
            }
            else
            {
                canvas.Translate(0, dst.Height);
                canvas.Scale(1, -1);
            }
            canvas.DrawBitmap(src, 0, 0);
            BaseImage = dst;
            CropRect = null;
        });
    }

    internal Snapshot Capture() => new(
        BaseImage.Copy(),
        Items.Select(i => i.Clone()).ToList(),
        CropRect,
        Background,
        Adjustments);

    internal void Restore(Snapshot s)
    {
        BaseImage = s.BaseImage.Copy();
        Items = s.Items.Select(i => i.Clone()).ToList();
        CropRect = s.Crop;
        Background = s.Background;
        Adjustments = s.Adjustments;
    }
}
