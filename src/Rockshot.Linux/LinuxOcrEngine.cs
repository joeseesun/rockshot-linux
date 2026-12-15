/**
 * [INPUT]: 依赖 ProcessRunner、ImageCodec、SkiaSharp、ZXing.Net、Rockshot.Core.Ocr、Rockshot.Core.Text.OcrText
 * [OUTPUT]: LinuxOcrResult、LinuxOcrEngine（RecognizeAsync、DecodeQr、DecodeQrAsync、ParseTesseractTsv、IsAvailable）
 * [POS]: Linux 本地离线 OCR 与二维码识别服务。全部位图缩放、落盘、语言探测与 ZXing 解码均在后台线程执行，避免阻塞 UI 线程。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Config;
using Rockshot.Core.Ocr;
using Rockshot.Core.Text;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace Rockshot.Linux;

public sealed record LinuxOcrResult(string PlainText, IReadOnlyList<OcrLine> Lines, string Engine);

public static class LinuxOcrEngine
{
    public static bool IsAvailable => ProcessRunner.Has("tesseract");

    public static Task<LinuxOcrResult> RecognizeAsync(SKBitmap bitmap, CancellationToken ct = default)
    {
        if (!ProcessRunner.Has("tesseract"))
            return Task.FromResult(new LinuxOcrResult("", [], "none"));

        return Task.Run(async () =>
        {
            var tmp = Path.Combine(Path.GetTempPath(), $"rockshot-ocr-{Guid.NewGuid():N}.png");
            try
            {
                // 小图 2x 上采样以提升中英文小字识别精度，输出坐标再除回 scale
                var scale = Math.Min(bitmap.Width, bitmap.Height) < 320 ? 2 : 1;
                using var prepared = scale == 2
                    ? bitmap.Resize(new SKImageInfo(bitmap.Width * 2, bitmap.Height * 2, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.High)
                    : bitmap.Copy();
                ImageCodec.Save(prepared, tmp, ImageFormat.Png);

                var lang = await DetectTesseractLangsAsync(ct).ConfigureAwait(false);
                var res = await ProcessRunner.RunAsync(
                    "tesseract",
                    [tmp, "stdout", "-l", lang, "--oem", "1", "--psm", "3", "tsv"],
                    timeoutMs: 15_000,
                    ct: ct).ConfigureAwait(false);

                if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
                    return new LinuxOcrResult("", [], "tesseract");

                var lines = ParseTesseractTsv(res.StdOut, scale);
                var text = OcrText.JoinLines(lines.Select(l => l.Text));
                return new LinuxOcrResult(text, lines, $"tesseract:{lang}");
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }, ct);
    }

    public static IReadOnlyList<OcrLine> ParseTesseractTsv(string tsv, double scale = 1.0)
    {
        var grouped = new Dictionary<(int Block, int Par, int Line), List<OcrWord>>();
        var inv = scale > 0 ? 1.0 / scale : 1.0;

        foreach (var raw in tsv.Split('\n'))
        {
            var cols = raw.TrimEnd('\r').Split('\t');
            if (cols.Length < 12) continue;
            if (!int.TryParse(cols[0], out var level) || level != 5) continue;
            var wordText = cols[11].Trim();
            if (wordText.Length == 0) continue;
            if (!int.TryParse(cols[2], out var block) || !int.TryParse(cols[3], out var par) || !int.TryParse(cols[4], out var line))
                continue;
            if (!double.TryParse(cols[6], out var left) || !double.TryParse(cols[7], out var top)
                || !double.TryParse(cols[8], out var width) || !double.TryParse(cols[9], out var height))
                continue;
            if (width <= 0 || height <= 0) continue;

            var key = (block, par, line);
            if (!grouped.TryGetValue(key, out var list))
                grouped[key] = list = [];
            list.Add(new OcrWord(wordText, new OcrBox(left * inv, top * inv, width * inv, height * inv)));
        }

        return grouped
            .OrderBy(kv => kv.Key.Block).ThenBy(kv => kv.Key.Par).ThenBy(kv => kv.Key.Line)
            .Select(kv => new OcrLine(kv.Value))
            .ToList();
    }

    private static string? cachedLang;
    private static async Task<string> DetectTesseractLangsAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref cachedLang) is { } existing)
            return existing;
        var res = await ProcessRunner.RunAsync("tesseract", ["--list-langs"], 2000, ct: ct).ConfigureAwait(false);
        var list = res.ExitCode == 0 ? res.StdOut : "";
        var hasChi = list.Contains("chi_sim", StringComparison.OrdinalIgnoreCase);
        var hasEng = list.Contains("eng", StringComparison.OrdinalIgnoreCase);
        var detected = (hasChi, hasEng) switch
        {
            (true, true) => "chi_sim+eng",
            (true, false) => "chi_sim",
            _ => "eng",
        };
        Volatile.Write(ref cachedLang, detected);
        return detected;
    }

    public static Task<string?> DecodeQrAsync(SKBitmap bitmap, CancellationToken ct = default) =>
        Task.Run(() => DecodeQr(bitmap), ct);

    public static string? DecodeQr(SKBitmap bitmap)
    {
        try
        {
            var source = new SkBitmapLuminanceSource(bitmap);
            var binarizer = new HybridBinarizer(source);
            var binary = new BinaryBitmap(binarizer);
            var reader = new MultiFormatReader();
            var hints = new Dictionary<DecodeHintType, object>
            {
                [DecodeHintType.TRY_HARDER] = true,
                [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat>
                {
                    BarcodeFormat.QR_CODE, BarcodeFormat.DATA_MATRIX, BarcodeFormat.AZTEC,
                    BarcodeFormat.PDF_417, BarcodeFormat.CODE_128, BarcodeFormat.EAN_13,
                },
            };
            var result = reader.decode(binary, hints);
            return result?.Text;
        }
        catch
        {
            return null;
        }
    }

    public static SKBitmap GenerateQr(string text, int size = 240)
    {
        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new EncodingOptions { Width = size, Height = size, Margin = 2 },
        };
        var data = writer.Write(text);
        var bmp = new SKBitmap(data.Width, data.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var dst = bmp.Bytes;
        Buffer.BlockCopy(data.Pixels, 0, dst, 0, Math.Min(dst.Length, data.Pixels.Length));
        // 直接按像素写入以保证跨平台颜色通道一致
        var px = new SKColor[data.Width * data.Height];
        for (var i = 0; i < px.Length; i++)
        {
            var o = i * 4;
            px[i] = new SKColor(data.Pixels[o + 2], data.Pixels[o + 1], data.Pixels[o], data.Pixels[o + 3]);
        }
        bmp.Pixels = px;
        return bmp;
    }

    private sealed class SkBitmapLuminanceSource : BaseLuminanceSource
    {
        public SkBitmapLuminanceSource(SKBitmap bmp) : base(bmp.Width, bmp.Height)
        {
            var pixels = bmp.Pixels;
            for (var i = 0; i < pixels.Length; i++)
            {
                var c = pixels[i];
                luminances[i] = (byte)((c.Red * 77 + c.Green * 150 + c.Blue * 29) >> 8);
            }
        }

        private SkBitmapLuminanceSource(byte[] luminances, int width, int height)
            : base(luminances, width, height) { }

        protected override LuminanceSource CreateLuminanceSource(byte[] newLuminances, int width, int height) =>
            new SkBitmapLuminanceSource(newLuminances, width, height);
    }
}
