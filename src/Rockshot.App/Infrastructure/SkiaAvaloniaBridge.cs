/**
 * [INPUT]: 依赖 SkiaSharp、Avalonia.Media.Imaging、Rockshot.Linux.ImageCodec
 * [OUTPUT]: SkiaAvaloniaBridge（ToAvaloniaBitmap 零压缩像素直拷、ReplaceSource 旧位图释放、TryLoadBitmap、SaveControlPng）、FontRegistry
 * [POS]: Avalonia UI 与 SkiaSharp 渲染引擎之间的唯一像素/字体桥接层。
 *        优先加载随包分发的霞鹜文楷（LXGW WenKai）、思源宋体、思源黑体、得意黑与 JetBrains Mono。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Rockshot.Core.Config;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Infrastructure;

internal static class SkiaAvaloniaBridge
{
    public static Bitmap ToAvaloniaBitmap(SKBitmap sk)
    {
        using var ownedConversion = ImageCodec.NormalizeForDirectCopy(sk, out var isRgba, out var skAlpha);
        var src = ownedConversion ?? sk;
        var width = Math.Max(1, src.Width);
        var height = Math.Max(1, src.Height);
        var pixelFormat = isRgba ? PixelFormat.Rgba8888 : PixelFormat.Bgra8888;
        var alphaFormat = skAlpha switch
        {
            SKAlphaType.Unpremul => AlphaFormat.Unpremul,
            SKAlphaType.Opaque => AlphaFormat.Opaque,
            _ => AlphaFormat.Premul,
        };

        var wb = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), pixelFormat, alphaFormat);
        using var fb = wb.Lock();
        ImageCodec.CopyPixelRows(src.GetPixels(), src.RowBytes, fb.Address, fb.RowBytes, width * 4, height);
        return wb;
    }

    public static void ReplaceSource(Image target, Bitmap? next)
    {
        var previous = target.Source as Bitmap;
        target.Source = next;
        if (!ReferenceEquals(previous, next))
            previous?.Dispose();
    }

    public static Bitmap? TryLoadBitmap(string path)
    {
        if (!File.Exists(path)) return null;
        try { return new Bitmap(path); }
        catch { return null; }
    }

    public static void SaveControlPng(Control control, string path, double dpi = 96)
    {
        var bounds = control.Bounds;
        var w = Math.Max(1, (int)Math.Ceiling(bounds.Width > 0 ? bounds.Width : control.DesiredSize.Width));
        var h = Math.Max(1, (int)Math.Ceiling(bounds.Height > 0 ? bounds.Height : control.DesiredSize.Height));
        using var rtb = new RenderTargetBitmap(new PixelSize(w, h), new Vector(dpi, dpi));
        rtb.Render(control);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        rtb.Save(path);
    }
}

internal static class FontRegistry
{
    private static readonly Dictionary<string, SKTypeface> Cache = new(StringComparer.OrdinalIgnoreCase);

    public sealed record FontOption(string Id, string Label, string FileName);

    /// <summary>按用户全局偏好排序：霞鹜文楷 > 思源宋体 > 思源黑体 > 得意黑 > 等宽/手写。</summary>
    public static readonly IReadOnlyList<FontOption> BundledFonts =
    [
        new("lxgw", "霞鹜文楷 LXGW WenKai", "LXGWWenKaiLite-Medium.ttf"),
        new("noto-serif", "思源宋体 Noto Serif SC", "NotoSerifSC-Bold.ttf"),
        new("noto-sans", "思源黑体 Noto Sans SC", "NotoSansSC-Bold.ttf"),
        new("smiley", "得意黑 SmileySans", "SmileySans-Oblique.ttf"),
        new("jetbrains", "JetBrains Mono", "JetBrainsMono-Medium.ttf"),
        new("caveat", "Caveat", "Caveat-Variable.ttf"),
    ];

    public static SKTypeface Resolve(string? idOrFamily = null, bool bold = false)
    {
        var key = $"{idOrFamily ?? "lxgw"}|{(bold ? "b" : "r")}";
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var opt = BundledFonts.FirstOrDefault(f =>
            string.Equals(f.Id, idOrFamily, StringComparison.OrdinalIgnoreCase)
            || string.Equals(f.Label, idOrFamily, StringComparison.OrdinalIgnoreCase))
            ?? BundledFonts[0];

        var fontsDir = Path.Combine(AppContext.BaseDirectory, "Fonts");
        var file = Path.Combine(fontsDir, opt.FileName);
        SKTypeface? tf = null;
        if (File.Exists(file))
            tf = SKTypeface.FromFile(file);

        tf ??= SKTypeface.FromFamilyName(
            idOrFamily ?? "Noto Sans CJK SC",
            bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal,
            SKFontStyleSlant.Upright);

        tf ??= SKTypeface.Default;
        Cache[key] = tf;
        return tf;
    }
}
