/**
 * [INPUT]: 依赖 SkiaSharp、Rockshot.Core.Config.ImageFormat
 * [OUTPUT]: ImageCodec（Encode/Decode/Load/Save/Crop/Scale/Extension/FormatFor）
 * [POS]: 跨平台图像编解码与位图裁剪工具，统一使用 SkiaSharp 输出 PNG / JPEG / WebP。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Config;
using SkiaSharp;

namespace Rockshot.Linux;

public static class ImageCodec
{
    public static string Extension(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => "jpg",
        ImageFormat.Webp => "webp",
        _ => "png",
    };

    public static ImageFormat FormatFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => ImageFormat.Jpeg,
        ".webp" => ImageFormat.Webp,
        _ => ImageFormat.Png,
    };

    public static byte[] Encode(SKBitmap bitmap, ImageFormat format, int quality = 92)
    {
        using var img = SKImage.FromBitmap(bitmap);
        var skFmt = format switch
        {
            ImageFormat.Jpeg => SKEncodedImageFormat.Jpeg,
            ImageFormat.Webp => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Png,
        };
        using var data = img.Encode(skFmt, quality);
        return data.ToArray();
    }

    public static void Save(SKBitmap bitmap, string path, ImageFormat? format = null, int quality = 92)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, Encode(bitmap, format ?? FormatFor(path), quality));
    }

    public static SKBitmap Decode(byte[] bytes)
    {
        var bmp = SKBitmap.Decode(bytes);
        return bmp ?? throw new InvalidOperationException("Failed to decode image bytes.");
    }

    public static SKBitmap Load(string path)
    {
        var bmp = SKBitmap.Decode(path);
        return bmp ?? throw new InvalidOperationException($"Failed to decode image: {path}");
    }

    public static SKBitmap Crop(SKBitmap source, SKRectI rect)
    {
        var x = Math.Clamp(rect.Left, 0, Math.Max(0, source.Width - 1));
        var y = Math.Clamp(rect.Top, 0, Math.Max(0, source.Height - 1));
        var w = Math.Clamp(rect.Width, 1, source.Width - x);
        var h = Math.Clamp(rect.Height, 1, source.Height - y);
        var dest = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(dest);
        canvas.DrawBitmap(source, new SKRectI(x, y, x + w, y + h), new SKRect(0, 0, w, h));
        return dest;
    }

    public static SKBitmap ResizeToMaxEdge(SKBitmap source, int maxEdge)
    {
        var longest = Math.Max(source.Width, source.Height);
        if (longest <= maxEdge || maxEdge <= 0) return source.Copy();
        var scale = (double)maxEdge / longest;
        var w = Math.Max(1, (int)Math.Round(source.Width * scale));
        var h = Math.Max(1, (int)Math.Round(source.Height * scale));
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        return source.Resize(info, SKFilterQuality.High) ?? source.Copy();
    }

    public static SKBitmap CreateDiagnosticBitmap(int width, int height, string label)
    {
        var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var bgPaint = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(width, height),
                [new SKColor(0x0F, 0x17, 0x2A), new SKColor(0x1E, 0x3A, 0x5F), new SKColor(0x1E, 0x29, 0x3B)],
                SKShaderTileMode.Clamp),
        };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        using var cardPaint = new SKPaint { Color = new SKColor(0xFF, 0xFF, 0xFF, 0x18), IsAntialias = true };
        canvas.DrawRoundRect(new SKRoundRect(new SKRect(48, 48, width - 48, height - 48), 18), cardPaint);

        using var textPaint = new SKPaint
        {
            Color = SKColors.White,
            TextSize = Math.Clamp(width / 22f, 20f, 44f),
            IsAntialias = true,
            FakeBoldText = true,
        };
        canvas.DrawText(label, 84, 128, textPaint);

        using var subPaint = new SKPaint
        {
            Color = new SKColor(0xCB, 0xD5, 0xE1),
            TextSize = 18f,
            IsAntialias = true,
        };
        canvas.DrawText($"Rockshot Linux · {width}×{height}", 84, 168, subPaint);
        return bmp;
    }
}
