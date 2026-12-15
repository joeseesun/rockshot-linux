/**
 * [INPUT]: 依赖 SkiaSharp、Annotate/AnnotateDocument、Infrastructure/FontRegistry、Rockshot.Core.Annotate.BackdropStudioMath、Rockshot.Core.Media.ImageAdjust
 * [OUTPUT]: AnnotateRenderer（唯一 SkiaSharp 渲染器：画布预览与最终导出完全一致，含美化 2.0 四背景源/8 套程序化纹理/5 套自然光影/8 种画布比例/同心 Inset/窗口顶栏/环境染色投影、全部标注工具、马赛克/骨架屏、保留马赛克的放大镜、印章、水印、原位补丁）
 * [POS]: 标注、快访预览、Mockup 与 Composer 共用同一套渐变与 Skia 渲染标准。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.App.Infrastructure;
using Rockshot.Core.Annotate;
using Rockshot.Core.Media;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Annotate;

internal static class AnnotateRenderer
{
    public static readonly (string Name, SKColor[] Stops)[] Gradients =
    [
        ("Slate", [new(0x0F, 0x17, 0x2A), new(0x33, 0x41, 0x55)]),
        ("Ocean", [new(0x1D, 0x4E, 0xD8), new(0x0E, 0xA5, 0xE9), new(0x0F, 0x17, 0x2A)]),
        ("Sunset", [new(0xF9, 0x73, 0x16), new(0xEC, 0x48, 0x99), new(0x63, 0x66, 0xF1)]),
        ("Forest", [new(0x06, 0x5F, 0x46), new(0x10, 0xB9, 0x81), new(0x0F, 0x17, 0x2A)]),
        ("Rose", [new(0xFB, 0x71, 0x85), new(0xF4, 0x3F, 0x5E), new(0x88, 0x13, 0x37)]),
        ("Paper", [new(0xF8, 0xFA, 0xFC), new(0xE2, 0xE8, 0xF0)]),
    ];

    public static readonly string[] SolidPresets =
    [
        "#1E293B", "#0F172A", "#F8FAFC", "#FAF7F2", "#312E81", "#064E3B", "#7C2D12", "#831843",
    ];

    public static SKBitmap Render(AnnotateDocument doc, bool includeBackground = true, Guid? selectedItemId = null)
    {
        using var content = RenderContentLayer(doc, selectedItemId);

        var cropped = doc.CropRect is { Width: > 4, Height: > 4 } cr
            ? ImageCodec.Crop(content, cr)
            : content.Copy();

        if (!includeBackground || !doc.Background.Enabled)
            return cropped;

        using var inner = cropped;
        var bg = doc.Background;
        var layout = doc.ComputeBackdropLayout();
        var outW = Math.Max(1, (int)Math.Ceiling(layout.CanvasWidth));
        var outH = Math.Max(1, (int)Math.Ceiling(layout.CanvasHeight));
        var output = new SKBitmap(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(output);

        var (shadowR, shadowG, shadowB) = DrawBackdrop(canvas, outW, outH, bg);

        var cardRect = new SKRect(
            (float)layout.CardRect.X,
            (float)layout.CardRect.Y,
            (float)(layout.CardRect.X + layout.CardRect.Width),
            (float)(layout.CardRect.Y + layout.CardRect.Height));
        using var cardRound = new SKRoundRect(cardRect, (float)layout.OuterCornerRadius);

        // 柔和投影（可选环境染色阴影）
        if (bg.ShadowBlur > 0)
        {
            var tint = bg.AmbientShadow
                ? BackdropStudioMath.AmbientShadowRgb(shadowR, shadowG, shadowB)
                : ((byte)0, (byte)0, (byte)0);
            var shadowColor = new SKColor(tint.Item1, tint.Item2, tint.Item3, 120);
            using var shadowPaint = new SKPaint
            {
                Color = shadowColor,
                IsAntialias = true,
                ImageFilter = SKImageFilter.CreateDropShadowOnly(0, bg.ShadowBlur * 0.35f, bg.ShadowBlur * 0.45f, bg.ShadowBlur * 0.45f, shadowColor),
            };
            canvas.DrawRoundRect(cardRound, shadowPaint);
        }

        canvas.Save();
        canvas.ClipRoundRect(cardRound, antialias: true);

        if (layout.Inset > 0 || bg.WindowChrome)
        {
            var (_, edgeColor) = bg.Inset > 0 ? doc.SampleOuterEdges(doc.ImageBounds) : (false, new SKColor(0x1E, 0x24, 0x30));
            using var cardBgPaint = new SKPaint { Color = bg.Inset > 0 ? edgeColor : new SKColor(0x1E, 0x24, 0x30) };
            canvas.DrawRect(cardRect, cardBgPaint);
        }

        if (bg.WindowChrome)
        {
            var chromeH = (float)layout.HeaderHeight;
            using var barPaint = new SKPaint { Color = new SKColor(0x1E, 0x24, 0x30) };
            canvas.DrawRect(cardRect.Left, cardRect.Top, cardRect.Width, chromeH, barPaint);
            SKColor[] dots = [new(0xEF, 0x44, 0x44), new(0xF5, 0x9E, 0x0B), new(0x22, 0xC5, 0x5E)];
            for (var i = 0; i < dots.Length; i++)
            {
                using var dp = new SKPaint { Color = dots[i], IsAntialias = true };
                canvas.DrawCircle(cardRect.Left + 18 + i * 20, cardRect.Top + chromeH / 2f, 5.5f, dp);
            }
        }

        var imgRect = new SKRect(
            (float)layout.ImageRect.X,
            (float)layout.ImageRect.Y,
            (float)(layout.ImageRect.X + layout.ImageRect.Width),
            (float)(layout.ImageRect.Y + layout.ImageRect.Height));
        using var innerRound = new SKRoundRect(imgRect, (float)layout.InnerCornerRadius);
        canvas.Save();
        canvas.ClipRoundRect(innerRound, antialias: true);
        canvas.DrawBitmap(inner, imgRect.Left, imgRect.Top);
        canvas.Restore();
        canvas.Restore();

        if (bg.Lighting != BackdropLightingKind.None)
            DrawLightingOverlay(canvas, outW, outH, bg.Lighting);

        return output;
    }

    private static (byte R, byte G, byte B) DrawBackdrop(SKCanvas canvas, int outW, int outH, BackgroundStyle bg)
    {
        var grad = Gradients[Math.Clamp(bg.GradientIndex, 0, Gradients.Length - 1)];
        var baseColor = grad.Stops[0];

        switch (bg.SourceKind)
        {
            case BackdropSourceKind.Solid when BackdropStudioMath.TryParseHexColor(bg.SolidHex, out var sr, out var sg, out var sb):
                using (var sp = new SKPaint { Color = new SKColor(sr, sg, sb) })
                    canvas.DrawRect(0, 0, outW, outH, sp);
                return (sr, sg, sb);

            case BackdropSourceKind.Pattern:
            {
                var spec = BackdropStudioMath.PresetFor(bg.Pattern);
                var (br, bgc, bb) = BackdropStudioMath.UnpackRgb(spec.BackgroundRgb);
                var (ir, ig, ib) = BackdropStudioMath.UnpackRgb(spec.InkRgb);
                using (var bgp = new SKPaint { Color = new SKColor(br, bgc, bb) })
                    canvas.DrawRect(0, 0, outW, outH, bgp);
                var inkAlpha = (byte)Math.Clamp((int)Math.Round(spec.InkAlpha * 255), 8, 220);
                DrawPattern(canvas, outW, outH, spec, new SKColor(ir, ig, ib, inkAlpha));
                return (br, bgc, bb);
            }

            case BackdropSourceKind.Wallpaper when !string.IsNullOrWhiteSpace(bg.WallpaperPath) && File.Exists(bg.WallpaperPath):
            {
                using var wp = ImageCodec.Load(bg.WallpaperPath!);
                using var darkBg = new SKPaint { Color = new SKColor(0x0F, 0x17, 0x2A) };
                canvas.DrawRect(0, 0, outW, outH, darkBg);

                var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = true };
                if (bg.WallpaperBlur > 0.5f)
                    paint.ImageFilter = SKImageFilter.CreateBlur(bg.WallpaperBlur, bg.WallpaperBlur);
                using (paint)
                {
                    if (bg.WallpaperFit == WallpaperFitMode.Tile)
                    {
                        using var shader = SKShader.CreateBitmap(wp, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
                        paint.Shader = shader;
                        canvas.DrawRect(0, 0, outW, outH, paint);
                    }
                    else
                    {
                        var dest = BackdropStudioMath.ComputeWallpaperRect(outW, outH, wp.Width, wp.Height, bg.WallpaperFit);
                        canvas.DrawBitmap(wp, new SKRect((float)dest.X, (float)dest.Y, (float)(dest.X + dest.Width), (float)(dest.Y + dest.Height)), paint);
                    }
                }
                if (bg.WallpaperDim > 0.005f)
                {
                    var dimAlpha = (byte)Math.Clamp((int)Math.Round(bg.WallpaperDim * 255f), 0, 200);
                    using var dimPaint = new SKPaint { Color = new SKColor(0, 0, 0, dimAlpha) };
                    canvas.DrawRect(0, 0, outW, outH, dimPaint);
                }
                return (20, 24, 38);
            }

            default:
                using (var bgPaint = new SKPaint
                {
                    Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(outW, outH), grad.Stops, SKShaderTileMode.Clamp),
                })
                    canvas.DrawRect(0, 0, outW, outH, bgPaint);
                return (baseColor.Red, baseColor.Green, baseColor.Blue);
        }
    }

    private static void DrawPattern(SKCanvas canvas, int outW, int outH, BackdropPatternPreset spec, SKColor ink)
    {
        var step = (float)Math.Max(8, spec.CellSize);
        using var fill = new SKPaint { Color = ink, IsAntialias = true };
        using var stroke = new SKPaint { Color = ink, Style = SKPaintStyle.Stroke, StrokeWidth = (float)Math.Max(0.8, spec.LineWidth), IsAntialias = true };

        switch (spec.Kind)
        {
            case BackdropPatternKind.Dots:
                for (var y = step * 0.5f; y < outH; y += step)
                for (var x = step * 0.5f; x < outW; x += step)
                    canvas.DrawCircle(x, y, (float)spec.LineWidth, fill);
                break;
            case BackdropPatternKind.Grid:
                for (var x = 0f; x <= outW; x += step) canvas.DrawLine(x, 0, x, outH, stroke);
                for (var y = 0f; y <= outH; y += step) canvas.DrawLine(0, y, outW, y, stroke);
                break;
            case BackdropPatternKind.Diagonal:
                for (var d = -outH; d < outW + outH; d += (int)step)
                    canvas.DrawLine(d, 0, d + outH, outH, stroke);
                break;
            case BackdropPatternKind.Crosshatch:
                for (var d = -outH; d < outW + outH; d += (int)step)
                {
                    canvas.DrawLine(d, 0, d + outH, outH, stroke);
                    canvas.DrawLine(d + outH, 0, d, outH, stroke);
                }
                break;
            case BackdropPatternKind.Ripples:
            {
                var cx = outW * 0.5f;
                var cy = outH * 0.5f;
                var maxR = MathF.Sqrt(outW * outW + outH * outH) * 0.65f;
                for (var r = step; r <= maxR; r += step)
                    canvas.DrawCircle(cx, cy, r, stroke);
                break;
            }
            case BackdropPatternKind.Topo:
                for (var y = step * 0.5f; y < outH + step; y += step * 0.7f)
                {
                    using var path = new SKPath();
                    path.MoveTo(0, y);
                    for (var x = 24f; x <= outW + 24f; x += 24f)
                        path.LineTo(x, y + MathF.Sin(x * 0.015f + y * 0.03f) * 14f);
                    canvas.DrawPath(path, stroke);
                }
                break;
            case BackdropPatternKind.Paper:
                for (var x = 0f; x < outW; x += step) canvas.DrawLine(x, 0, x, outH, stroke);
                break;
            case BackdropPatternKind.Fluted:
                for (var x = 0f; x < outW; x += step)
                {
                    using var fp = new SKPaint
                    {
                        Shader = SKShader.CreateLinearGradient(
                            new SKPoint(x, 0), new SKPoint(x + step * 0.55f, 0),
                            [new SKColor(255, 255, 255, 40), new SKColor(0, 0, 0, 0)],
                            SKShaderTileMode.Clamp),
                    };
                    canvas.DrawRect(x, 0, step * 0.55f, outH, fp);
                }
                break;
        }
    }

    private static void DrawLightingOverlay(SKCanvas canvas, int outW, int outH, BackdropLightingKind lighting)
    {
        switch (lighting)
        {
            case BackdropLightingKind.WindowFrame:
            case BackdropLightingKind.Blinds:
            {
                using var shade = new SKPaint { Color = new SKColor(5, 8, 16, 38), IsAntialias = true };
                var rays = lighting == BackdropLightingKind.Blinds ? 8 : 3;
                var stripW = outW / (rays * 1.4f);
                canvas.Save();
                canvas.RotateDegrees(-18, outW * 0.5f, outH * 0.5f);
                for (var i = 0; i < rays; i++)
                    canvas.DrawRect(i * stripW * 1.5f - 40f, -outH, stripW * 0.55f, outH * 3f, shade);
                canvas.Restore();
                break;
            }
            case BackdropLightingKind.Foliage:
            {
                using var leaf = new SKPaint { Color = new SKColor(4, 9, 8, 30), IsAntialias = true };
                (float Fx, float Fy, float Fr)[] spots = [(0.14f, 0.18f, 0.18f), (0.32f, 0.08f, 0.14f), (0.78f, 0.22f, 0.20f), (0.88f, 0.72f, 0.17f), (0.18f, 0.84f, 0.16f)];
                foreach (var (fx, fy, fr) in spots)
                    canvas.DrawOval(outW * fx, outH * fy, outW * fr, outH * fr * 0.65f, leaf);
                break;
            }
            case BackdropLightingKind.StudioBeam:
            {
                var cx = outW * 0.22f;
                var cy = outH * 0.15f;
                var rad = MathF.Max(outW, outH) * 0.75f;
                using var beam = new SKPaint
                {
                    Shader = SKShader.CreateRadialGradient(
                        new SKPoint(cx, cy), rad,
                        [new SKColor(255, 250, 230, 58), new SKColor(255, 250, 230, 0)],
                        SKShaderTileMode.Clamp),
                };
                canvas.DrawRect(0, 0, outW, outH, beam);
                break;
            }
            case BackdropLightingKind.Prism:
            {
                using var prism = new SKPaint
                {
                    Shader = SKShader.CreateLinearGradient(
                        new SKPoint(0, 0), new SKPoint(outW, outH * 0.8f),
                        [
                            new SKColor(255, 255, 255, 0),
                            new SKColor(236, 72, 153, 34),
                            new SKColor(56, 189, 248, 34),
                            new SKColor(255, 255, 255, 0),
                        ],
                        [0.20f, 0.45f, 0.60f, 0.85f],
                        SKShaderTileMode.Clamp),
                };
                canvas.DrawRect(0, 0, outW, outH, prism);
                break;
            }
        }
    }

    private static SKBitmap RenderContentLayer(AnnotateDocument doc, Guid? selectedItemId = null)
    {
        var baseBmp = ApplyAdjustments(doc.BaseImage, doc.Adjustments);
        using var canvas = new SKCanvas(baseBmp);

        // 第一层：马赛克/打码与原位补丁先落到底图，这样后续放大镜才能原样放大打码结果
        foreach (var item in doc.Items)
        {
            if (item is BoxAnnotation { Kind: BoxKind.Blur } blur)
                DrawRedact(canvas, baseBmp, blur);
            else if (item is PatchAnnotation patch)
                DrawPatch(canvas, patch);
        }

        // 第二层：聚光灯遮罩
        var spotlights = doc.Items.OfType<BoxAnnotation>().Where(b => b.Kind == BoxKind.Spotlight).ToList();
        if (spotlights.Count > 0)
            DrawSpotlights(canvas, baseBmp.Width, baseBmp.Height, spotlights);

        // 抓取当前已打码底图快照供放大镜采样
        SKBitmap? snapshotForLens = doc.Items.OfType<MagnifierAnnotation>().Any() ? baseBmp.Copy() : null;
        try
        {
            foreach (var item in doc.Items)
            {
                switch (item)
                {
                    case BoxAnnotation { Kind: BoxKind.Blur or BoxKind.Spotlight }:
                    case PatchAnnotation:
                        break;
                    case BoxAnnotation box:
                        DrawBox(canvas, box);
                        break;
                    case LineAnnotation line:
                        DrawLine(canvas, line);
                        break;
                    case StrokeAnnotation stroke:
                        DrawStroke(canvas, stroke);
                        break;
                    case TextAnnotation text:
                        DrawText(canvas, text);
                        break;
                    case CounterAnnotation counter:
                        DrawCounter(canvas, counter);
                        break;
                    case MagnifierAnnotation mag when snapshotForLens is not null:
                        DrawMagnifier(canvas, snapshotForLens, mag);
                        break;
                    case StampAnnotation stamp:
                        DrawStamp(canvas, stamp);
                        break;
                    case MeasureAnnotation measure:
                        DrawMeasure(canvas, measure);
                        break;
                    case WatermarkAnnotation wm:
                        DrawWatermark(canvas, baseBmp.Width, baseBmp.Height, wm);
                        break;
                }
            }

            if (selectedItemId is { } selId &&
                doc.Items.FirstOrDefault(i => i.Id == selId) is TextAnnotation selectedText)
            {
                AnnotateTextHandles.DrawSelectionChrome(canvas, selectedText);
            }
        }
        finally
        {
            snapshotForLens?.Dispose();
        }

        return baseBmp;
    }

    private static SKBitmap ApplyAdjustments(SKBitmap src, ImageAdjustments adj)
    {
        var copy = src.Copy();
        if (adj.IsIdentity) return copy;
        var px = copy.Pixels;
        var bgra = new byte[px.Length * 4];
        for (var i = 0; i < px.Length; i++)
        {
            var o = i * 4;
            bgra[o] = px[i].Blue;
            bgra[o + 1] = px[i].Green;
            bgra[o + 2] = px[i].Red;
            bgra[o + 3] = px[i].Alpha;
        }
        ImageAdjust.Apply(bgra, copy.Width, copy.Height, adj);
        for (var i = 0; i < px.Length; i++)
        {
            var o = i * 4;
            px[i] = new SKColor(bgra[o + 2], bgra[o + 1], bgra[o], bgra[o + 3]);
        }
        copy.Pixels = px;
        return copy;
    }

    private static void DrawRedact(SKCanvas canvas, SKBitmap surface, BoxAnnotation box)
    {
        var r = Normalize(box.Rect);
        if (r.Width < 2 || r.Height < 2) return;
        var ri = SKRectI.Round(r);
        ri.Intersect(new SKRectI(0, 0, surface.Width, surface.Height));
        if (ri.Width < 2 || ri.Height < 2) return;

        switch (box.Redact)
        {
            case RedactStyle.Solid:
                using (var p = new SKPaint { Color = new SKColor(0x0F, 0x17, 0x2A), IsAntialias = true })
                    canvas.DrawRoundRect(new SKRoundRect(r, 4), p);
                break;

            case RedactStyle.Skeleton:
                using (var bg = new SKPaint { Color = new SKColor(0xE2, 0xE8, 0xF0), IsAntialias = true })
                    canvas.DrawRoundRect(new SKRoundRect(r, 6), bg);
                using (var bar = new SKPaint { Color = new SKColor(0xCB, 0xD5, 0xE1), IsAntialias = true })
                {
                    var y = r.Top + 6;
                    var row = 0;
                    while (y + 10 < r.Bottom)
                    {
                        var wFrac = row % 2 == 0 ? 0.85f : 0.62f;
                        canvas.DrawRoundRect(new SKRoundRect(new SKRect(r.Left + 8, y, r.Left + 8 + (r.Width - 16) * wFrac, Math.Min(y + 10, r.Bottom - 4)), 4), bar);
                        y += 16;
                        row++;
                    }
                }
                break;

            case RedactStyle.Blur:
                using (var sub = ImageCodec.Crop(surface, ri))
                {
                    var sigma = Math.Clamp(box.BlurIntensity * 1.1f + 1f, 2f, 24f);
                    using var p = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma) };
                    canvas.Save();
                    canvas.ClipRect(r);
                    canvas.DrawBitmap(sub, ri.Left, ri.Top, p);
                    canvas.Restore();
                }
                break;

            default: // Mosaic
                var block = Math.Clamp((int)Math.Round(4 + box.BlurIntensity * 1.4), 4, 36);
                using (var sub = ImageCodec.Crop(surface, ri))
                {
                    var smallW = Math.Max(1, sub.Width / block);
                    var smallH = Math.Max(1, sub.Height / block);
                    using var small = sub.Resize(new SKImageInfo(smallW, smallH, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.None);
                    using var p = new SKPaint { FilterQuality = SKFilterQuality.None };
                    canvas.DrawBitmap(small, new SKRect(0, 0, smallW, smallH), r, p);
                }
                break;
        }
    }

    private static void DrawPatch(SKCanvas canvas, PatchAnnotation patch)
    {
        var r = Normalize(patch.Rect);
        canvas.DrawBitmap(patch.PatchPixels, r);
        if (string.IsNullOrEmpty(patch.ReplacementText)) return;
        using var paint = new SKPaint
        {
            Color = patch.TextColor,
            TextSize = patch.FontSize,
            Typeface = FontRegistry.Resolve(patch.FontId),
            IsAntialias = true,
        };
        canvas.DrawText(patch.ReplacementText, r.Left + 2, r.Bottom - Math.Max(2, r.Height * 0.18f), paint);
    }

    private static void DrawSpotlights(SKCanvas canvas, int w, int h, List<BoxAnnotation> spots)
    {
        using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        path.AddRect(new SKRect(0, 0, w, h));
        foreach (var s in spots)
        {
            var nr = Normalize(s.Rect);
            var rad = Math.Clamp(s.CornerRadius, 0f, Math.Min(nr.Width, nr.Height) / 2f);
            path.AddRoundRect(new SKRoundRect(nr, rad));
        }
        var opacity = Math.Clamp(spots[^1].SpotlightOpacity, 0.10f, 0.90f);
        var alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255), 25, 230);
        using var dim = new SKPaint { Color = new SKColor(0, 0, 0, alpha), IsAntialias = true };
        canvas.DrawPath(path, dim);
    }

    private static void DrawBox(SKCanvas canvas, BoxAnnotation box)
    {
        var r = Normalize(box.Rect);
        using var p = new SKPaint
        {
            Color = box.Color,
            StrokeWidth = box.StrokeWidth,
            IsAntialias = true,
            Style = box.Kind == BoxKind.FilledRectangle ? SKPaintStyle.Fill : SKPaintStyle.Stroke,
            PathEffect = DashFor(box.Pattern, box.StrokeWidth),
        };
        if (box.Kind == BoxKind.Ellipse) canvas.DrawOval(r, p);
        else
        {
            var rad = Math.Clamp(box.CornerRadius, 0f, Math.Min(r.Width, r.Height) / 2f);
            canvas.DrawRoundRect(new SKRoundRect(r, rad), p);
        }
    }

    private static void DrawLine(SKCanvas canvas, LineAnnotation line)
    {
        var ctrl = ComputeCurveControl(line.A, line.B, line.Curve);
        using var path = new SKPath();
        path.MoveTo(line.A);
        if (line.Curve == ArrowCurve.Straight) path.LineTo(line.B);
        else path.QuadTo(ctrl, line.B);

        if (line.ContrastHalo)
        {
            using var halo = new SKPaint
            {
                Color = new SKColor(255, 255, 255, 210),
                StrokeWidth = line.StrokeWidth + 3.5f,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round,
                IsAntialias = true,
            };
            canvas.DrawPath(path, halo);
        }

        using var p = new SKPaint
        {
            Color = line.Color,
            StrokeWidth = line.StrokeWidth,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            IsAntialias = true,
            PathEffect = DashFor(line.Pattern, line.StrokeWidth),
        };
        canvas.DrawPath(path, p);

        if (line.Arrow)
        {
            var from = line.Curve == ArrowCurve.Straight ? line.A : ctrl;
            var angle = MathF.Atan2(line.B.Y - from.Y, line.B.X - from.X);
            var headLen = Math.Max(14f, line.StrokeWidth * 4.2f);
            var p1 = new SKPoint(line.B.X - headLen * MathF.Cos(angle - 0.45f), line.B.Y - headLen * MathF.Sin(angle - 0.45f));
            var p2 = new SKPoint(line.B.X - headLen * MathF.Cos(angle + 0.45f), line.B.Y - headLen * MathF.Sin(angle + 0.45f));
            using var head = new SKPath();
            head.MoveTo(line.B);
            head.LineTo(p1);
            head.LineTo(p2);
            head.Close();
            using var fill = new SKPaint { Color = line.Color, Style = SKPaintStyle.Fill, IsAntialias = true };
            canvas.DrawPath(head, fill);
        }
    }

    private static SKPoint ComputeCurveControl(SKPoint a, SKPoint b, ArrowCurve curve)
    {
        var mid = new SKPoint((a.X + b.X) / 2f, (a.Y + b.Y) / 2f);
        if (curve == ArrowCurve.Straight) return mid;
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var sign = curve == ArrowCurve.Left ? -0.22f : 0.22f;
        return new SKPoint(mid.X - dy * sign, mid.Y + dx * sign);
    }

    private static void DrawStroke(SKCanvas canvas, StrokeAnnotation stroke)
    {
        if (stroke.Points.Count < 2) return;
        using var path = new SKPath();
        path.MoveTo(stroke.Points[0]);
        for (var i = 1; i < stroke.Points.Count; i++) path.LineTo(stroke.Points[i]);

        using var p = new SKPaint
        {
            Color = stroke.Highlighter ? stroke.Color.WithAlpha(100) : stroke.Color,
            StrokeWidth = stroke.Highlighter ? Math.Max(16f, stroke.StrokeWidth * 4f) : stroke.StrokeWidth,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true,
        };
        canvas.DrawPath(path, p);
    }

    private static void DrawText(SKCanvas canvas, TextAnnotation text)
    {
        if (string.IsNullOrEmpty(text.Text)) return;
        var metrics = AnnotateTextHandles.Measure(text);
        var box = metrics.Bounds;
        using var paint = new SKPaint
        {
            Color = text.PillBackground ? SKColors.White : text.Color,
            TextSize = text.FontSize,
            Typeface = FontRegistry.Resolve(text.FontId, text.Bold),
            FakeBoldText = text.Bold,
            IsAntialias = true,
        };

        if (text.PillBackground)
        {
            using var bg = new SKPaint { Color = text.Color, IsAntialias = true };
            canvas.DrawRoundRect(new SKRoundRect(box, 8), bg);
        }

        var textBlockH = metrics.Lines.Count * metrics.LineHeight;
        var topOffset = Math.Max(metrics.PadY, (box.Height - textBlockH) * 0.5f);
        for (var i = 0; i < metrics.Lines.Count; i++)
            canvas.DrawText(metrics.Lines[i], box.Left + metrics.PadX, box.Top + topOffset + (i + 0.85f) * metrics.LineHeight, paint);
    }

    private static void DrawCounter(SKCanvas canvas, CounterAnnotation c)
    {
        if (c.PointerTip is { } tip)
        {
            using var p = new SKPaint { Color = c.Color, StrokeWidth = 3f, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
            canvas.DrawLine(c.Center, tip, p);
        }
        using var ring = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.DrawCircle(c.Center, c.Radius + 2f, ring);
        using var fill = new SKPaint { Color = c.Color, IsAntialias = true };
        canvas.DrawCircle(c.Center, c.Radius, fill);

        using var txt = new SKPaint
        {
            Color = SKColors.White,
            TextSize = c.Radius * 1.15f,
            TextAlign = SKTextAlign.Center,
            FakeBoldText = true,
            IsAntialias = true,
        };
        canvas.DrawText(c.Number.ToString(), c.Center.X, c.Center.Y + c.Radius * 0.42f, txt);
    }

    private static void DrawMagnifier(SKCanvas canvas, SKBitmap snapshot, MagnifierAnnotation m)
    {
        // 光锥连线
        using var cone = new SKPaint { Color = new SKColor(255, 255, 255, 110), StrokeWidth = 2f, IsAntialias = true };
        canvas.DrawLine(m.Source, m.Lens, cone);
        canvas.DrawCircle(m.Source, 6f, cone);

        // 镜片内放大采样（保留已施加的马赛克）
        var sampleR = m.Radius / Math.Max(1.2f, m.Zoom);
        var srcRect = new SKRect(m.Source.X - sampleR, m.Source.Y - sampleR, m.Source.X + sampleR, m.Source.Y + sampleR);
        var dstRect = new SKRect(m.Lens.X - m.Radius, m.Lens.Y - m.Radius, m.Lens.X + m.Radius, m.Lens.Y + m.Radius);

        canvas.Save();
        using var clip = new SKPath();
        clip.AddCircle(m.Lens.X, m.Lens.Y, m.Radius);
        canvas.ClipPath(clip, antialias: true);
        using var samplePaint = new SKPaint { FilterQuality = SKFilterQuality.High };
        canvas.DrawBitmap(snapshot, srcRect, dstRect, samplePaint);
        canvas.Restore();

        using var border = new SKPaint { Color = m.Color, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.5f, m.StrokeWidth), IsAntialias = true };
        canvas.DrawCircle(m.Lens, m.Radius, border);
    }

    private static void DrawStamp(SKCanvas canvas, StampAnnotation s)
    {
        var (label, bg) = s.Sticker switch
        {
            "zhHighlight" => ("重点", new SKColor(0xDC, 0x26, 0x26)),
            "approved" => ("APPROVED", new SKColor(0x16, 0xA3, 0x4A)),
            "rejected" => ("REJECTED", new SKColor(0xDC, 0x26, 0x26)),
            "draft" => ("DRAFT", new SKColor(0xD9, 0x77, 0x06)),
            "heart" => ("♥", new SKColor(0xE1, 0x1D, 0x48)),
            _ => (s.Sticker.ToUpperInvariant(), s.Color),
        };
        using var tp = new SKPaint
        {
            Color = SKColors.White,
            TextSize = 20f * s.Scale,
            Typeface = FontRegistry.Resolve("noto-sans", bold: true),
            FakeBoldText = true,
            IsAntialias = true,
            TextAlign = SKTextAlign.Center,
        };
        var w = Math.Max(60f, tp.MeasureText(label) + 28f);
        var h = 36f * s.Scale;
        var rect = new SKRect(s.Center.X - w / 2, s.Center.Y - h / 2, s.Center.X + w / 2, s.Center.Y + h / 2);

        canvas.Save();
        canvas.RotateDegrees(-8, s.Center.X, s.Center.Y);
        using var fill = new SKPaint { Color = bg, IsAntialias = true };
        canvas.DrawRoundRect(new SKRoundRect(rect, 8), fill);
        using var stroke = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 2f, IsAntialias = true };
        canvas.DrawRoundRect(new SKRoundRect(rect, 8), stroke);
        canvas.DrawText(label, s.Center.X, s.Center.Y + 7f * s.Scale, tp);
        canvas.Restore();
    }

    private static void DrawMeasure(SKCanvas canvas, MeasureAnnotation m)
    {
        var dx = m.B.X - m.A.X;
        var dy = m.B.Y - m.A.Y;
        var dist = MathF.Sqrt(dx * dx + dy * dy);

        using var p = new SKPaint { Color = m.Color, StrokeWidth = 2f, IsAntialias = true };
        canvas.DrawLine(m.A, m.B, p);
        canvas.DrawCircle(m.A, 4f, p);
        canvas.DrawCircle(m.B, 4f, p);

        var label = $"{Math.Round(dist)} px";
        using var tp = new SKPaint { Color = SKColors.White, TextSize = 13f, IsAntialias = true, FakeBoldText = true };
        var tw = tp.MeasureText(label);
        var mid = new SKPoint((m.A.X + m.B.X) / 2f, (m.A.Y + m.B.Y) / 2f);
        var pill = new SKRect(mid.X - tw / 2 - 8, mid.Y - 12, mid.X + tw / 2 + 8, mid.Y + 12);
        using var pillBg = new SKPaint { Color = m.Color, IsAntialias = true };
        canvas.DrawRoundRect(new SKRoundRect(pill, 6), pillBg);
        canvas.DrawText(label, pill.Left + 8, pill.Bottom - 7, tp);
    }

    private static void DrawWatermark(SKCanvas canvas, int w, int h, WatermarkAnnotation wm)
    {
        if (string.IsNullOrWhiteSpace(wm.Text)) return;
        var alpha = (byte)Math.Clamp((int)(wm.Opacity * 255), 16, 180);
        using var tp = new SKPaint
        {
            Color = wm.Color.WithAlpha(alpha),
            TextSize = 24f,
            Typeface = FontRegistry.Resolve("lxgw"),
            IsAntialias = true,
        };

        if (wm.Style == WatermarkStyle.Single)
        {
            tp.TextAlign = SKTextAlign.Right;
            canvas.DrawText(wm.Text, w - 24, h - 20, tp);
            return;
        }

        canvas.Save();
        canvas.RotateDegrees(-24, w / 2f, h / 2f);
        var stepX = Math.Max(180f, tp.MeasureText(wm.Text) + 90f);
        const float stepY = 120f;
        for (var y = -h; y < h * 2; y += (int)stepY)
        for (var x = -w; x < w * 2; x += (int)stepX)
            canvas.DrawText(wm.Text, x, y, tp);
        canvas.Restore();
    }

    private static SKPathEffect? DashFor(StrokePattern pattern, float width) => pattern switch
    {
        StrokePattern.Dashed => SKPathEffect.CreateDash([width * 3.5f, width * 2.2f], 0),
        StrokePattern.Dotted => SKPathEffect.CreateDash([width, width * 2f], 0),
        _ => null,
    };

    public static SKRect Normalize(SKRect r) =>
        new(Math.Min(r.Left, r.Right), Math.Min(r.Top, r.Bottom), Math.Max(r.Left, r.Right), Math.Max(r.Top, r.Bottom));
}
