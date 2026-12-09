/**
 * [INPUT]: 依赖 Rockshot.Linux（SingleInstance、SecretStore、SystemIntegration、ImageCodec、OcrEngine、CloudShareService、HotkeyService）
 * [OUTPUT]: Linux 平台抽象层实证单测
 * [POS]: 验证 Unix Socket IPC、密钥存储、XDG .desktop 注册、二维码编解码、Tesseract TSV 词框解析与 Skia 图像编解码。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Config;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.Core.Tests;

public class LinuxPlatformTests
{
    [Fact]
    public async Task SingleInstanceUnixSocketForwardsArgs()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rs-ipc-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            using var primary = new LinuxSingleInstance(dir);
            Assert.True(primary.TryAcquire());

            var received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            primary.Listen(args => received.TrySetResult(args));

            using var second = new LinuxSingleInstance(dir);
            Assert.False(second.TryAcquire());
            Assert.True(second.Forward(["capture", "area"]));

            var got = await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(["capture", "area"], got);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SecretStorePersistsAndDeletesInFallbackFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rs-sec-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var store = new LinuxSecretStore(dir);
            store.Set("translate:endpoint", "sk-test-123");
            Assert.Equal("sk-test-123", store.Get("translate:endpoint"));
            store.Delete("translate:endpoint");
            Assert.Null(store.Get("translate:endpoint"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ImageCodecEncodesPngJpegWebpAndCrops()
    {
        using var bmp = ImageCodec.CreateDiagnosticBitmap(320, 200, "Codec Test");
        foreach (var fmt in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Webp })
        {
            var bytes = ImageCodec.Encode(bmp, fmt);
            Assert.True(bytes.Length > 100);
            using var decoded = ImageCodec.Decode(bytes);
            Assert.Equal(320, decoded.Width);
            Assert.Equal(200, decoded.Height);
        }
        using var crop = ImageCodec.Crop(bmp, new SKRectI(20, 30, 120, 110));
        Assert.Equal(100, crop.Width);
        Assert.Equal(80, crop.Height);
    }

    [Fact]
    public void QrRoundTripAndTesseractTsvParsingWork()
    {
        using var qr = LinuxOcrEngine.GenerateQr("https://blog.qiaomu.ai/rockshot", 260);
        Assert.Equal("https://blog.qiaomu.ai/rockshot", LinuxOcrEngine.DecodeQr(qr));

        const string sampleTsv = """
            level	page_num	block_num	par_num	line_num	word_num	left	top	width	height	conf	text
            5	1	1	1	1	1	20	40	80	24	96	Hello
            5	1	1	1	1	2	110	40	100	24	94	Rockshot
            5	1	1	1	2	1	20	80	120	24	92	Linux
            """;
        var lines = LinuxOcrEngine.ParseTesseractTsv(sampleTsv, scale: 2.0);
        Assert.Equal(2, lines.Count);
        Assert.Equal("Hello Rockshot", lines[0].Text);
        Assert.Equal(10, lines[0].Words[0].Box.X);
        Assert.Equal(20, lines[0].Words[0].Box.Y);
        Assert.Equal("Linux", lines[1].Text);
    }

    [Fact]
    public void DesktopUrlProtocolAndCliCommandsGenerateValidEntries()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rs-xdg-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var desktop = LinuxSystemIntegration.EnsureUrlProtocol("/usr/bin/rockshot", dir);
            var text = File.ReadAllText(desktop);
            Assert.Contains("MimeType=x-scheme-handler/rockshot;", text);
            Assert.Contains("\"/usr/bin/rockshot\" %u", text);
            Assert.Equal("rockshot capture area", LinuxSystemIntegration.CliCommandFor(ShortcutAction.Area));
            LinuxSystemIntegration.RemoveUrlProtocol(dir);
            Assert.False(File.Exists(desktop));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void CloudExtractJsonPathResolvesNestedUrls()
    {
        const string json = """{"status":200,"data":{"url":"https://i.ibb.co/abc/shot.png"}}""";
        Assert.Equal("https://i.ibb.co/abc/shot.png", CloudShareService.ExtractJsonPath(json, "data.url"));
        Assert.Null(CloudShareService.ExtractJsonPath(json, "data.missing"));
    }

    [Fact]
    public void X11KeysymMapsStandardKeys()
    {
        Assert.Equal(0xFF61UL, LinuxHotkeyService.ToXKeysym("PrintScreen"));
        Assert.Equal((ulong)'4', LinuxHotkeyService.ToXKeysym("4"));
        Assert.Equal((ulong)'v', LinuxHotkeyService.ToXKeysym("V"));
        Assert.Equal(0xFFBEUL, LinuxHotkeyService.ToXKeysym("F1"));
    }
}
