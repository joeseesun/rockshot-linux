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
    public async Task SingleInstanceDisposePreservesSocketForNonOwnerAndRemovesForOwner()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rs-ipc-own-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var firstWait = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondWait = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = new Queue<TaskCompletionSource<string[]>>([firstWait, secondWait]);
            var gate = new object();

            var primary = new LinuxSingleInstance(dir);
            Assert.True(primary.TryAcquire());
            primary.Listen(args =>
            {
                lock (gate)
                {
                    if (pending.Count > 0) pending.Dequeue().TrySetResult(args);
                }
            });
            Assert.True(File.Exists(primary.SocketPath));

            using (var forwarder1 = new LinuxSingleInstance(dir))
            {
                Assert.False(forwarder1.TryAcquire());
                Assert.True(forwarder1.Forward(["capture", "area"]));
            }
            Assert.Equal(["capture", "area"], await firstWait.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.True(File.Exists(primary.SocketPath));

            using (var forwarder2 = new LinuxSingleInstance(dir))
            {
                Assert.False(forwarder2.TryAcquire());
                Assert.True(forwarder2.Forward(["capture", "fullscreen"]));
            }
            Assert.Equal(["capture", "fullscreen"], await secondWait.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.True(File.Exists(primary.SocketPath));

            primary.Dispose();
            Assert.False(File.Exists(primary.SocketPath));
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

            var srcIcon = Path.Combine(dir, "source.png");
            File.WriteAllBytes(srcIcon, [0x89, 0x50, 0x4E, 0x47]);
            var installedIcon = LinuxSystemIntegration.EnsureDesktopIcon(srcIcon, dir);
            Assert.NotNull(installedIcon);
            Assert.True(File.Exists(installedIcon));
            Assert.EndsWith(Path.Combine("hicolor", "512x512", "apps", $"{LinuxSystemIntegration.IconName}.png"), installedIcon);
            Assert.Equal([0x89, 0x50, 0x4E, 0x47], File.ReadAllBytes(installedIcon));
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

    [Fact]
    public void TryRunBytesDrainsLargeStderrAndDoesNotHangOnInheritedChildFd()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var bytes = ProcessRunner.TryRunBytes(
            "/bin/sh",
            ["-c", "dd if=/dev/zero bs=1024 count=256 2>/dev/null >&2; printf 'rockshot-ok'; sleep 5 &"],
            timeoutMs: 2000);
        sw.Stop();

        Assert.NotNull(bytes);
        Assert.Equal("rockshot-ok", System.Text.Encoding.ASCII.GetString(bytes!));
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Expected fast return without waiting for inherited child FD, took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void WriteStdinDetachedTimesOutWhenChildBlocksLargeStdin()
    {
        var payload = new byte[256 * 1024];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ok = ProcessRunner.WriteStdinDetached("/bin/sh", ["-c", "sleep 5"], payload, timeoutMs: 250);
        sw.Stop();

        Assert.False(ok);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Expected bounded timeout on blocked >64KB stdin, took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task ReadStreamChunkSamplesContinuousStreamAndComputesPcmRms()
    {
        var chunk = await ProcessRunner.ReadStreamChunkAsync(
            "/bin/dd",
            ["if=/dev/zero", "bs=1024"],
            targetBytes: 1280,
            timeoutMs: 1000);

        Assert.NotNull(chunk);
        Assert.Equal(1280, chunk!.Length);
        Assert.Equal(0.0, LinuxMediaRecorder.ComputePcm16LeRms(chunk), precision: 6);

        var loudPcm = new byte[256];
        for (var i = 0; i < loudPcm.Length / 2; i++)
        {
            short sample = (i % 2 == 0) ? (short)16384 : (short)-16384;
            loudPcm[i * 2] = (byte)(sample & 0xFF);
            loudPcm[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        var rms = LinuxMediaRecorder.ComputePcm16LeRms(loudPcm);
        Assert.InRange(rms, 0.49, 0.51);
    }

    [Fact]
    public async Task VideoRecorderDrainsPipeSendsSigIntAndNeverDeadlocksSyncContext()
    {
        var marker = Path.Combine(Path.GetTempPath(), $"rs-sigint-{Guid.NewGuid():N}.txt");
        try
        {
            using var proc = LinuxMediaRecorder.StartProcess(
                "/bin/sh",
                [
                    "-c",
                    $"trap 'printf moov-ok > \"{marker}\"; exit 0' INT; dd if=/dev/zero bs=1024 count=256 2>/dev/null >&2; printf ready > \"{marker}\"; while :; do sleep 0.05; done"
                ],
                redirectStdin: false);

            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (!File.Exists(marker) && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Assert.True(File.Exists(marker), "Recorder child failed to drain >64KB stderr and reach ready state.");

            var prevCtx = SynchronizationContext.Current;
            var deadlockTrapCtx = new RejectPostSynchronizationContext();
            Task stopTask;
            SynchronizationContext.SetSynchronizationContext(deadlockTrapCtx);
            try
            {
                stopTask = LinuxMediaRecorder.StopVideoProcessAsync(proc, useSigInt: true, graceTimeoutMs: 2000);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevCtx);
            }

            await stopTask;
            Assert.Equal(0, deadlockTrapCtx.PostCount);
            Assert.True(proc.HasExited);
            Assert.Equal("moov-ok", File.ReadAllText(marker));
        }
        finally
        {
            try { if (File.Exists(marker)) File.Delete(marker); } catch { }
        }
    }

    private sealed class RejectPostSynchronizationContext : SynchronizationContext
    {
        public int PostCount;
        public override void Post(SendOrPostCallback d, object? state) => Interlocked.Increment(ref PostCount);
        public override void Send(SendOrPostCallback d, object? state) => Interlocked.Increment(ref PostCount);
    }
}
