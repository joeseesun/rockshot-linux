/**
 * [INPUT]: 依赖 SkiaSharp、Avalonia.Input、Annotate/AnnotateDocument、Infrastructure/FontRegistry、Rockshot.Core.Annotate.TextAnnotationRules
 * [OUTPUT]: AnnotateTextHandles（Linux SkiaSharp 文本框自适应换行排版度量、8 手柄选中态绘制、防角柄吞噬命中测试、光标映射与四边/四角缩放几何）
 * [POS]: 从 AnnotateWindow 解耦文本框交互几何与渲染辅助逻辑，避免主窗口文件继续膨胀。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia.Input;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Annotate;
using SkiaSharp;

namespace Rockshot.App.Annotate;

internal static class AnnotateTextHandles
{
    public readonly record struct TextLayoutMetrics(
        IReadOnlyList<string> Lines,
        float LineHeight,
        float PadX,
        float PadY,
        float NaturalOuterHeight,
        SKRect Bounds);

    public static TextLayoutMetrics Measure(TextAnnotation text)
    {
        var size = (float)TextAnnotationRules.ClampFontSize(text.FontSize);
        var (padXRaw, padYRaw) = TextAnnotationRules.LabelPadding(size, text.PillBackground);
        var padX = text.PillBackground ? Math.Max(10f, (float)padXRaw) : (float)padXRaw;
        var padY = text.PillBackground ? Math.Max(6f, (float)padYRaw) : (float)padYRaw;

        using var paint = new SKPaint
        {
            TextSize = size,
            Typeface = FontRegistry.Resolve(text.FontId, text.Bold),
            FakeBoldText = text.Bold,
            IsAntialias = true,
        };

        var lines = WrapLines(text.Text, text.MaxWidth, paint);
        var lineH = size * 1.32f;
        var measuredW = lines.Count > 0 ? lines.Max(l => paint.MeasureText(l)) : 0f;
        var contentW = text.MaxWidth is > 0
            ? Math.Max(text.MaxWidth.Value, measuredW)
            : Math.Max(measuredW, 24f);
        var contentH = Math.Max(lines.Count * lineH, size * 1.32f);
        var naturalOuterH = contentH + padY * 2f;
        var outerH = Math.Max(naturalOuterH, text.MinHeight ?? 0f);
        var bounds = SKRect.Create(text.Origin.X, text.Origin.Y, contentW + padX * 2f, outerH);
        return new TextLayoutMetrics(lines, lineH, padX, padY, naturalOuterH, bounds);
    }

    private static List<string> WrapLines(string raw, float? maxWidth, SKPaint paint)
    {
        var paragraphs = (raw ?? string.Empty).Split('\n');
        if (maxWidth is not > 0)
            return [.. paragraphs];

        var limit = Math.Max((float)TextAnnotationRules.MinBoxWidth, maxWidth.Value);
        var result = new List<string>();
        foreach (var para in paragraphs)
        {
            if (para.Length == 0 || paint.MeasureText(para) <= limit)
            {
                result.Add(para);
                continue;
            }
            var start = 0;
            while (start < para.Length)
            {
                var end = start + 1;
                var lastBreak = -1;
                while (end <= para.Length && paint.MeasureText(para[start..end]) <= limit)
                {
                    if (char.IsWhiteSpace(para[end - 1]))
                        lastBreak = end;
                    end++;
                }
                var takeEnd = end > para.Length
                    ? para.Length
                    : (lastBreak > start ? lastBreak : Math.Max(start + 1, end - 1));
                result.Add(para[start..takeEnd].TrimEnd());
                start = takeEnd;
                while (start < para.Length && para[start] == ' ')
                    start++;
            }
        }
        return result;
    }

    public static TextBoxHitZone HitTest(TextAnnotation text, SKPoint pt)
    {
        var b = text.Bounds();
        return TextAnnotationRules.HitTestTextBox(pt.X - b.Left, pt.Y - b.Top, b.Width, b.Height);
    }

    public static StandardCursorType? CursorForZone(TextBoxHitZone zone) => zone switch
    {
        TextBoxHitZone.TopLeft or TextBoxHitZone.BottomRight => StandardCursorType.TopLeftCorner,
        TextBoxHitZone.TopRight or TextBoxHitZone.BottomLeft => StandardCursorType.TopRightCorner,
        TextBoxHitZone.Top or TextBoxHitZone.Bottom => StandardCursorType.SizeNorthSouth,
        TextBoxHitZone.Left or TextBoxHitZone.Right => StandardCursorType.SizeWestEast,
        _ => null,
    };

    public static void DrawSelectionChrome(SKCanvas canvas, TextAnnotation text)
    {
        var r = text.Bounds();
        var accent = new SKColor(0x3B, 0x82, 0xF6);
        using (var fill = new SKPaint { Color = new SKColor(0x3B, 0x82, 0xF6, 0x16), IsAntialias = true })
            canvas.DrawRoundRect(new SKRoundRect(r, 4f), fill);

        using (var border = new SKPaint
        {
            Color = accent,
            StrokeWidth = 1.5f,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
        })
        {
            canvas.DrawRoundRect(new SKRoundRect(r, 4f), border);
        }

        using var handleFill = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var handleStroke = new SKPaint
        {
            Color = accent,
            StrokeWidth = 1.5f,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
        };

        const float hs = 8f;
        SKPoint[] corners =
        [
            new(r.Left, r.Top),
            new(r.Right, r.Top),
            new(r.Left, r.Bottom),
            new(r.Right, r.Bottom),
        ];
        foreach (var pt in corners)
        {
            var cr = new SKRoundRect(SKRect.Create(pt.X - hs / 2f, pt.Y - hs / 2f, hs, hs), 2f);
            canvas.DrawRoundRect(cr, handleFill);
            canvas.DrawRoundRect(cr, handleStroke);
        }

        const float pw = 6f;
        const float phEdge = 6f;
        var vPillH = Math.Clamp(r.Height * 0.42f, 10f, 22f);
        var hPillW = Math.Clamp(r.Width * 0.42f, 12f, 24f);
        SKRect[] pills =
        [
            SKRect.Create(r.Left - pw / 2f, r.MidY - vPillH / 2f, pw, vPillH),
            SKRect.Create(r.Right - pw / 2f, r.MidY - vPillH / 2f, pw, vPillH),
            SKRect.Create(r.MidX - hPillW / 2f, r.Top - phEdge / 2f, hPillW, phEdge),
            SKRect.Create(r.MidX - hPillW / 2f, r.Bottom - phEdge / 2f, hPillW, phEdge),
        ];
        foreach (var pill in pills)
        {
            var rad = Math.Min(pill.Width, pill.Height) / 2f;
            var rr = new SKRoundRect(pill, rad);
            canvas.DrawRoundRect(rr, handleFill);
            canvas.DrawRoundRect(rr, handleStroke);
        }
    }

    public static void ApplyResizeDrag(
        TextAnnotation text,
        TextBoxHitZone zone,
        SKRect startBounds,
        float startFontSize,
        float? startMaxWidth,
        float? startMinHeight,
        SKPoint p)
    {
        var metrics = Measure(text);
        if (zone == TextBoxHitZone.Right)
        {
            var newOuterW = Math.Max((float)TextAnnotationRules.MinBoxWidth, p.X - startBounds.Left);
            text.MaxWidth = Math.Max((float)TextAnnotationRules.MinBoxWidth, newOuterW - metrics.PadX * 2f);
            return;
        }

        if (zone == TextBoxHitZone.Left)
        {
            var rightEdge = startBounds.Right;
            var newOuterW = Math.Max((float)TextAnnotationRules.MinBoxWidth, rightEdge - p.X);
            text.MaxWidth = Math.Max((float)TextAnnotationRules.MinBoxWidth, newOuterW - metrics.PadX * 2f);
            var next = text.Bounds();
            text.Origin = new SKPoint(rightEdge - next.Width, startBounds.Top);
            return;
        }

        if (zone == TextBoxHitZone.Bottom)
        {
            var proposedH = p.Y - startBounds.Top;
            var minH = TextAnnotationRules.ResolveExplicitMinHeight(proposedH, metrics.NaturalOuterHeight);
            text.MinHeight = minH is { } v ? (float)v : null;
            text.Origin = new SKPoint(startBounds.Left, startBounds.Top);
            return;
        }

        if (zone == TextBoxHitZone.Top)
        {
            var bottomEdge = startBounds.Bottom;
            var proposedH = bottomEdge - p.Y;
            var minH = TextAnnotationRules.ResolveExplicitMinHeight(proposedH, metrics.NaturalOuterHeight);
            text.MinHeight = minH is { } v ? (float)v : null;
            var next = text.Bounds();
            text.Origin = new SKPoint(startBounds.Left, bottomEdge - next.Height);
            return;
        }

        var pinX = zone is TextBoxHitZone.TopLeft or TextBoxHitZone.BottomLeft ? startBounds.Right : startBounds.Left;
        var pinY = zone is TextBoxHitZone.TopLeft or TextBoxHitZone.TopRight ? startBounds.Bottom : startBounds.Top;
        var rawWidth = zone is TextBoxHitZone.TopLeft or TextBoxHitZone.BottomLeft ? pinX - p.X : p.X - pinX;
        var newWidth = Math.Max((float)TextAnnotationRules.MinBoxWidth, rawWidth);
        text.FontSize = (float)TextAnnotationRules.ScaleFontSize(startFontSize, startBounds.Width, newWidth);

        var ratio = startBounds.Width > 1f ? newWidth / startBounds.Width : 1f;
        if (startMaxWidth is > 0f && startBounds.Width > 1f)
            text.MaxWidth = Math.Max((float)TextAnnotationRules.MinBoxWidth, startMaxWidth.Value * ratio);

        var scaledMinH = TextAnnotationRules.ScaleExplicitMinHeight(startMinHeight, ratio, Measure(text).NaturalOuterHeight);
        text.MinHeight = scaledMinH is { } mh ? (float)mh : null;

        var nextBounds = text.Bounds();
        var nextX = zone is TextBoxHitZone.TopLeft or TextBoxHitZone.BottomLeft ? pinX - nextBounds.Width : pinX;
        var nextY = zone is TextBoxHitZone.TopLeft or TextBoxHitZone.TopRight ? pinY - nextBounds.Height : pinY;
        text.Origin = new SKPoint(nextX, nextY);
    }
}
