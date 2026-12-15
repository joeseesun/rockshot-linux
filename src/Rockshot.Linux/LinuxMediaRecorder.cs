/**
 * [INPUT]: 依赖 ProcessRunner、LinuxScreenGrabber、Rockshot.Core.Config.RecordingSection、Rockshot.Core.Media.GifEncoder & FrameScaler & RecordingMath、libc kill(SIGINT)
 * [OUTPUT]: LinuxMediaRecorder（MP4 录屏 / GIF 录屏 / PulseAudio+PipeWire 音频混音 / 非阻塞实时麦克风电平采样）
 * [POS]: Linux 录屏引擎。X11 走 ffmpeg x11grab + pulse 混音（q 键优雅收尾）；Wayland 优先 wf-recorder（SIGINT 写入 MP4 moov 原子）；全程后台排空管道避免 64KB 死锁。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Diagnostics;
using System.Runtime.InteropServices;
using Rockshot.Core.Capture;
using Rockshot.Core.Config;
using Rockshot.Core.Media;
using Rockshot.Core.Platform;
using SkiaSharp;

namespace Rockshot.Linux;

public sealed class LinuxMediaRecorder : IDisposable
{
    private const int SigInt = 2;

    private readonly DisplayCapabilities caps;
    private readonly object stateLock = new();
    private Process? ffmpegProc;
    private bool activeProcUsesSigInt;
    private bool starting;
    private CancellationTokenSource? gifCts;
    private Task? gifTask;
    private string? activeOutputPath;
    private bool disposed;

    public bool IsRecording
    {
        get
        {
            lock (stateLock)
            {
                return starting
                    || ffmpegProc is { HasExited: false }
                    || gifTask is { IsCompleted: false };
            }
        }
    }

    public DateTimeOffset StartedAt { get; private set; }
    public string? OutputPath => activeOutputPath;

    public LinuxMediaRecorder(DisplayCapabilities? caps = null)
    {
        this.caps = caps ?? DisplayBackendDetector.DetectCurrent();
    }

    public static bool CanRecordVideo => ProcessRunner.Has("ffmpeg") || ProcessRunner.Has("wf-recorder");

    public async Task StartAsync(SKRectI region, RockshotConfig.RecordingSection options, string outputPath)
    {
        lock (stateLock)
        {
            if (starting || ffmpegProc is { HasExited: false } || gifTask is { IsCompleted: false })
                throw new InvalidOperationException("Already recording.");
            starting = true;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            activeOutputPath = outputPath;
            StartedAt = DateTimeOffset.UtcNow;

            if (options.Output == RecordingOutput.Gif)
            {
                StartGifLoop(region, options, outputPath);
                return;
            }

            if (caps.IsWayland && ProcessRunner.Has("wf-recorder"))
            {
                var args = new List<string>
                {
                    "-g", $"{region.Left},{region.Top} {region.Width}x{region.Height}",
                    "-r", Math.Clamp(options.Fps, 10, 60).ToString(),
                    "-f", outputPath,
                };
                if (options.Microphone || options.SystemAudio) args.Add("--audio");
                var proc = StartProcess("wf-recorder", args, redirectStdin: false);
                lock (stateLock)
                {
                    ffmpegProc = proc;
                    activeProcUsesSigInt = true;
                }
                return;
            }

            if (ProcessRunner.Has("ffmpeg"))
            {
                var w = Math.Max(2, region.Width - (region.Width % 2));
                var h = Math.Max(2, region.Height - (region.Height % 2));
                var fps = Math.Clamp(options.Fps, 10, 60);
                var display = Environment.GetEnvironmentVariable("DISPLAY") ?? ":0";
                var crf = options.Quality switch
                {
                    RecordingQuality.High => "20",
                    RecordingQuality.Medium => "26",
                    _ => "32",
                };

                var args = new List<string>
                {
                    "-y", "-loglevel", "error",
                    "-f", "x11grab",
                    "-framerate", fps.ToString(),
                    "-video_size", $"{w}x{h}",
                    "-draw_mouse", options.ShowCursor ? "1" : "0",
                    "-i", $"{display}+{region.Left},{region.Top}",
                };

                var audioInputs = 0;
                if (options.SystemAudio && await TryGetDefaultMonitorSourceAsync().ConfigureAwait(false) is { } monitor)
                {
                    args.AddRange(["-f", "pulse", "-i", monitor]);
                    audioInputs++;
                }
                if (options.Microphone && ProcessRunner.Has("pactl"))
                {
                    args.AddRange(["-f", "pulse", "-i", "default"]);
                    audioInputs++;
                }
                if (audioInputs == 2)
                    args.AddRange(["-filter_complex", "[1:a][2:a]amix=inputs=2:duration=longest[a]", "-map", "0:v", "-map", "[a]"]);

                args.AddRange([
                    "-c:v", "libx264", "-preset", "veryfast", "-crf", crf,
                    "-pix_fmt", "yuv420p",
                    "-movflags", "+faststart",
                ]);
                if (audioInputs > 0) args.AddRange(["-c:a", "aac", "-b:a", "128k"]);
                args.Add(outputPath);

                var proc = StartProcess("ffmpeg", args, redirectStdin: true);
                lock (stateLock)
                {
                    ffmpegProc = proc;
                    activeProcUsesSigInt = false;
                }
                return;
            }

            StartGifLoop(region, options, outputPath);
        }
        finally
        {
            lock (stateLock) starting = false;
        }
    }

    private void StartGifLoop(SKRectI region, RockshotConfig.RecordingSection options, string outputPath)
    {
        var cts = new CancellationTokenSource();
        var ct = cts.Token;
        var fps = Math.Clamp(Math.Min(options.Fps, 15), 5, 15);

        var task = Task.Run(async () =>
        {
            var scale = Math.Min(1.0, Math.Min(960.0 / Math.Max(1, region.Width), 720.0 / Math.Max(1, region.Height)));
            var outW = Math.Max(2, (int)Math.Round(region.Width * scale));
            var outH = Math.Max(2, (int)Math.Round(region.Height * scale));
            using var fs = File.Create(outputPath);
            using var enc = new GifEncoder(fs, outW, outH);

            var delayMs = Math.Max(60, 1000 / fps);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var shot = LinuxScreenGrabber.GrabRegion(region, options.ShowCursor, caps);
                    using var scaled = shot.Bitmap.Width == outW && shot.Bitmap.Height == outH
                        ? shot.Bitmap.Copy()
                        : shot.Bitmap.Resize(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.Medium);
                    var bgra = new byte[outW * outH * 4];
                    var pixels = scaled.Pixels;
                    for (var i = 0; i < pixels.Length; i++)
                    {
                        var o = i * 4;
                        bgra[o] = pixels[i].Blue;
                        bgra[o + 1] = pixels[i].Green;
                        bgra[o + 2] = pixels[i].Red;
                        bgra[o + 3] = pixels[i].Alpha;
                    }
                    enc.AddFrame(new PixelFrame(outW, outH, bgra), delayMs);
                }
                catch { }
                try { await Task.Delay(delayMs, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
            enc.Finish();
        }, ct);

        lock (stateLock)
        {
            gifCts = cts;
            gifTask = task;
        }
    }

    public async Task<string?> StopAsync()
    {
        CancellationTokenSource? cts;
        Task? gTask;
        Process? proc;
        bool useSigInt;
        string? outPath;

        lock (stateLock)
        {
            cts = gifCts;
            gTask = gifTask;
            gifCts = null;
            gifTask = null;

            proc = ffmpegProc;
            useSigInt = activeProcUsesSigInt;
            ffmpegProc = null;
            activeProcUsesSigInt = false;
            outPath = activeOutputPath;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            if (gTask is not null)
            {
                try { await gTask.ConfigureAwait(false); } catch { }
            }
            cts.Dispose();
            return outPath;
        }

        if (proc is not null)
        {
            try
            {
                await StopVideoProcessAsync(proc, useSigInt).ConfigureAwait(false);
            }
            finally
            {
                proc.Dispose();
            }
        }
        return outPath;
    }

    internal static async Task StopVideoProcessAsync(Process proc, bool useSigInt, int graceTimeoutMs = 4000)
    {
        if (proc.HasExited) return;

        // wf-recorder ignores "q" on stdin and requires SIGINT to write the MP4 moov atom.
        if (useSigInt)
        {
            if (!TrySendSigInt(proc))
                ProcessRunner.TryKill(proc);
        }
        else
        {
            var wroteQuit = false;
            try
            {
                await proc.StandardInput.WriteAsync("q").ConfigureAwait(false);
                await proc.StandardInput.FlushAsync().ConfigureAwait(false);
                proc.StandardInput.Close();
                wroteQuit = true;
            }
            catch { }

            if (!wroteQuit)
                TrySendSigInt(proc);
        }

        using var cts = new CancellationTokenSource(graceTimeoutMs);
        try
        {
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ProcessRunner.TryKill(proc);
            try
            {
                using var killWait = new CancellationTokenSource(500);
                await proc.WaitForExitAsync(killWait.Token).ConfigureAwait(false);
            }
            catch { }
        }
    }

    public static async Task<double> ProbeMicLevelRmsAsync(CancellationToken ct = default)
    {
        if (!ProcessRunner.Has("parec")) return 0.0;
        var bytes = await ProcessRunner.ReadStreamChunkAsync(
            "parec",
            ["--format=s16le", "--rate=16000", "--channels=1", "--latency-msec=40"],
            targetBytes: 1280,
            timeoutMs: 220,
            ct: ct).ConfigureAwait(false);
        return ComputePcm16LeRms(bytes);
    }

    public static double ProbeMicLevelRms() =>
        Task.Run(() => ProbeMicLevelRmsAsync()).GetAwaiter().GetResult();

    internal static double ComputePcm16LeRms(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 64) return 0.0;
        double sum = 0;
        var samples = bytes.Length / 2;
        for (var i = 0; i < samples; i++)
        {
            var lo = bytes[i * 2];
            var hi = bytes[i * 2 + 1];
            var sample = (short)(lo | (hi << 8)) / 32768.0;
            sum += sample * sample;
        }
        return Math.Sqrt(sum / samples);
    }

    private static async Task<string?> TryGetDefaultMonitorSourceAsync()
    {
        if (!ProcessRunner.Has("pactl")) return null;
        var res = await ProcessRunner.RunAsync("pactl", ["get-default-sink"], 1500).ConfigureAwait(false);
        if (res.ExitCode != 0) return null;
        var sink = res.StdOut.Trim();
        return string.IsNullOrEmpty(sink) ? null : sink + ".monitor";
    }

    internal static Process StartProcess(string file, IEnumerable<string> args, bool redirectStdin)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardInput = redirectStdin,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {file}");
        _ = DrainStreamAsync(proc.StandardOutput.BaseStream);
        _ = DrainStreamAsync(proc.StandardError.BaseStream);
        return proc;
    }

    private static async Task DrainStreamAsync(Stream stream)
    {
        try
        {
            await stream.CopyToAsync(Stream.Null).ConfigureAwait(false);
        }
        catch { }
    }

    internal static bool TrySendSigInt(Process proc)
    {
        try
        {
            if (proc.HasExited) return true;
            if (!OperatingSystem.IsWindows())
                return PosixKill(proc.Id, SigInt) == 0;
        }
        catch { }
        return false;
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int PosixKill(int pid, int sig);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        _ = Task.Run(async () =>
        {
            try { await StopAsync().ConfigureAwait(false); } catch { }
        });
    }
}
