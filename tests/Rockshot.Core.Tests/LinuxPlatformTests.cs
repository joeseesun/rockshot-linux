/**
 * [INPUT]: 依赖 Rockshot.Linux（SingleInstance、SecretStore、SystemIntegration、ImageCodec、OcrEngine、CloudShareService、HotkeyService、ProcessRunner、LinuxMediaRecorder）
 * [OUTPUT]: Linux 平台抽象层实证单测
 * [POS]: 验证 Unix Socket IPC、异步密钥存储、XDG .desktop 注册、二维码编解码、Tesseract TSV 词框解析、>64KB 管道与继承句柄防死锁、录屏 SIGINT 收尾、像素直拷步幅与壁纸 mtime 缓存。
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

    [Fact]
    public unsafe void DirectPixelCopyHandlesContiguousPaddedStrideAndColorConversion()
    {
        using var bgra = new SKBitmap(4, 3, SKColorType.Bgra8888, SKAlphaType.Premul);
        bgra.SetPixel(0, 0, new SKColor(0x11, 0x22, 0x33, 0xFF));
        bgra.SetPixel(3, 2, new SKColor(0xAA, 0xBB, 0xCC, 0xFF));

        using var normBgra = ImageCodec.NormalizeForDirectCopy(bgra, out var isRgba, out var alpha);
        Assert.Null(normBgra);
        Assert.False(isRgba);
        Assert.Equal(SKAlphaType.Premul, alpha);

        const int dstStride = 24; // 4*4 = 16 bytes + 8 bytes row padding
        var dstBuffer = new byte[dstStride * 3];
        Array.Fill(dstBuffer, (byte)0xEE);
        fixed (byte* dstPtr = dstBuffer)
        {
            ImageCodec.CopyPixelRows(bgra.GetPixels(), bgra.RowBytes, (IntPtr)dstPtr, dstStride, 4 * 4, 3);
        }

        // BGRA byte order at (0,0): B=0x33, G=0x22, R=0x11, A=0xFF
        Assert.Equal((byte)0x33, dstBuffer[0]);
        Assert.Equal((byte)0x22, dstBuffer[1]);
        Assert.Equal((byte)0x11, dstBuffer[2]);
        Assert.Equal((byte)0xFF, dstBuffer[3]);
        // Padding bytes at end of row 0 untouched
        Assert.Equal((byte)0xEE, dstBuffer[16]);
        Assert.Equal((byte)0xEE, dstBuffer[23]);
        // BGRA byte order at (3,2): offset = 2 * 24 + 3 * 4 = 60
        Assert.Equal((byte)0xCC, dstBuffer[60]);
        Assert.Equal((byte)0xBB, dstBuffer[61]);
        Assert.Equal((byte)0xAA, dstBuffer[62]);
        Assert.Equal((byte)0xFF, dstBuffer[63]);

        using var gray = new SKBitmap(2, 2, SKColorType.Gray8, SKAlphaType.Opaque);
        using var converted = ImageCodec.NormalizeForDirectCopy(gray, out var grayIsRgba, out var grayAlpha);
        Assert.NotNull(converted);
        Assert.False(grayIsRgba);
        Assert.Equal(SKAlphaType.Premul, grayAlpha);
        Assert.Equal(SKColorType.Bgra8888, converted!.ColorType);
    }

    [Fact]
    public void TryLoadCachedImageCachesByPathAndMtimeAndReloadsOnModification()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rs-wpcache-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "wall.png");
        try
        {
            using (var bmp1 = ImageCodec.CreateDiagnosticBitmap(120, 80, "W1"))
                ImageCodec.Save(bmp1, path, ImageFormat.Png);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            var beforeLoads = ImageCodec.CachedImageDiskLoads;
            var img1 = ImageCodec.TryLoadCachedImage(path);
            var afterFirst = ImageCodec.CachedImageDiskLoads;
            var img2 = ImageCodec.TryLoadCachedImage(path);
            var afterSecond = ImageCodec.CachedImageDiskLoads;

            Assert.NotNull(img1);
            Assert.Same(img1, img2);
            Assert.Equal(beforeLoads + 1, afterFirst);
            Assert.Equal(afterFirst, afterSecond);
            Assert.Equal(120, img1!.Width);

            using (var bmp2 = ImageCodec.CreateDiagnosticBitmap(200, 140, "W2"))
                ImageCodec.Save(bmp2, path, ImageFormat.Png);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

            var img3 = ImageCodec.TryLoadCachedImage(path);
            Assert.NotNull(img3);
            Assert.Equal(200, img3!.Width);
            Assert.Equal(afterSecond + 1, ImageCodec.CachedImageDiskLoads);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task SecretStoreAsyncAndDecodeQrAsyncRunOffSyncContext()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rs-sec-async-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var store = new LinuxSecretStore(dir);
            await store.SetAsync("cloud:secret", "tok-abc");
            Assert.True(store.TryGetCached("cloud:secret", out var cached));
            Assert.Equal("tok-abc", cached);
            Assert.Equal("tok-abc", await store.GetAsync("cloud:secret"));

            var freshReader = new LinuxSecretStore(dir);
            Assert.False(freshReader.TryGetCached("cloud:secret", out _));
            Assert.Equal("tok-abc", await freshReader.GetAsync("cloud:secret"));

            await store.DeleteAsync("cloud:secret");
            Assert.Null(await store.GetAsync("cloud:secret"));

            using var qr = LinuxOcrEngine.GenerateQr("https://rockshot.qiaomu.ai", 240);
            Assert.Equal("https://rockshot.qiaomu.ai", await LinuxOcrEngine.DecodeQrAsync(qr));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
