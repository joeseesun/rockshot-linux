/**
 * [INPUT]: 依赖 SkiaSharp、Rockshot.Core.Config.ImageFormat
 * [OUTPUT]: ImageCodec（Encode/Decode/Load/TryLoadCachedImage/Save/Crop/ResizeToMaxEdge/NormalizeForDirectCopy/CopyPixelRows/Extension/FormatFor）
 * [POS]: 跨平台图像编解码、直接像素缓冲复制与按 (path, mtime) 缓存壁纸的统一工具层。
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

    private sealed record CachedImageEntry(string FullPath, DateTime LastWriteUtc, long Length, SKImage Image);
    private static readonly object ImageCacheLock = new();
    private static readonly List<CachedImageEntry> ImageCache = [];
    private const int MaxCachedImages = 4;
    internal static int CachedImageDiskLoads;

    public static SKImage? TryLoadCachedImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string fullPath;
        DateTime mtimeUtc;
        long length;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            fullPath = fi.FullName;
            mtimeUtc = fi.LastWriteTimeUtc;
            length = fi.Length;
        }
        catch
        {
            return null;
        }

        lock (ImageCacheLock)
        {
            for (var i = 0; i < ImageCache.Count; i++)
            {
                var entry = ImageCache[i];
                if (string.Equals(entry.FullPath, fullPath, StringComparison.Ordinal)
                    && entry.LastWriteUtc == mtimeUtc
                    && entry.Length == length)
                {
                    if (i > 0)
                    {
                        ImageCache.RemoveAt(i);
                        ImageCache.Insert(0, entry);
                    }
                    return entry.Image;
                }
            }
        }

        SKImage loaded;
        try
        {
            using var bmp = Load(fullPath);
            loaded = SKImage.FromBitmap(bmp);
            Interlocked.Increment(ref CachedImageDiskLoads);
        }
        catch
        {
            return null;
        }

        lock (ImageCacheLock)
        {
            for (var i = ImageCache.Count - 1; i >= 0; i--)
            {
                if (string.Equals(ImageCache[i].FullPath, fullPath, StringComparison.Ordinal))
                {
                    ImageCache[i].Image.Dispose();
                    ImageCache.RemoveAt(i);
                }
            }

            ImageCache.Insert(0, new CachedImageEntry(fullPath, mtimeUtc, length, loaded));
            while (ImageCache.Count > MaxCachedImages)
            {
                var evicted = ImageCache[^1];
                ImageCache.RemoveAt(ImageCache.Count - 1);
                evicted.Image.Dispose();
            }
            return loaded;
        }
    }

    public static SKBitmap? NormalizeForDirectCopy(SKBitmap sk, out bool isRgba, out SKAlphaType alphaType)
    {
        if (sk.ColorType is SKColorType.Bgra8888 or SKColorType.Rgba8888 && sk.GetPixels() != IntPtr.Zero)
        {
            isRgba = sk.ColorType == SKColorType.Rgba8888;
            alphaType = sk.AlphaType is SKAlphaType.Unpremul or SKAlphaType.Opaque ? sk.AlphaType : SKAlphaType.Premul;
            return null;
        }

        var converted = new SKBitmap(Math.Max(1, sk.Width), Math.Max(1, sk.Height), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(converted);
        canvas.DrawBitmap(sk, 0, 0);
        isRgba = false;
        alphaType = SKAlphaType.Premul;
        return converted;
    }

    public static unsafe void CopyPixelRows(
        IntPtr src,
        int srcRowBytes,
        IntPtr dst,
        int dstRowBytes,
        int rowBytesToCopy,
        int height)
    {
        if (src == IntPtr.Zero || dst == IntPtr.Zero || rowBytesToCopy <= 0 || height <= 0)
            return;
        if (srcRowBytes < rowBytesToCopy || dstRowBytes < rowBytesToCopy)
            throw new ArgumentOutOfRangeException(nameof(rowBytesToCopy), "Row stride is smaller than copied row byte length.");

        var srcPtr = (byte*)src;
        var dstPtr = (byte*)dst;
        if (srcRowBytes == rowBytesToCopy && dstRowBytes == rowBytesToCopy)
        {
            var total = (long)rowBytesToCopy * height;
            Buffer.MemoryCopy(srcPtr, dstPtr, total, total);
            return;
        }

        for (var y = 0; y < height; y++)
        {
            Buffer.MemoryCopy(
                srcPtr + (long)y * srcRowBytes,
                dstPtr + (long)y * dstRowBytes,
                dstRowBytes,
                rowBytesToCopy);
        }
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
