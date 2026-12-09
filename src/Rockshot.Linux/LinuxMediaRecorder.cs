/**
 * [INPUT]: 依赖 ProcessRunner、LinuxScreenGrabber、Rockshot.Core.Config.RecordingSection、Rockshot.Core.Media.GifEncoder & FrameScaler & RecordingMath
 * [OUTPUT]: LinuxMediaRecorder（MP4 录屏 / GIF 录屏 / PulseAudio+PipeWire 音频混音 / 实时麦克风电平采样）
 * [POS]: Linux 录屏引擎。X11 走 ffmpeg x11grab + pulse 混音；Wayland 优先 wf-recorder，缺失时退回按帧抓取 + Core GifEncoder/ffmpeg。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Diagnostics;
using Rockshot.Core.Capture;
using Rockshot.Core.Config;
using Rockshot.Core.Media;
using Rockshot.Core.Platform;
using SkiaSharp;

namespace Rockshot.Linux;

public sealed class LinuxMediaRecorder : IDisposable
{
    private readonly DisplayCapabilities caps;
    private Process? ffmpegProc;
    private CancellationTokenSource? gifCts;
    private Task? gifTask;
    private string? activeOutputPath;
    private bool disposed;

    public bool IsRecording => ffmpegProc is { HasExited: false } || gifTask is { IsCompleted: false };
    public DateTimeOffset StartedAt { get; private set; }
    public string? OutputPath => activeOutputPath;

    public LinuxMediaRecorder(DisplayCapabilities? caps = null)
    {
        this.caps = caps ?? DisplayBackendDetector.DetectCurrent();
    }

    public static bool CanRecordVideo => ProcessRunner.Has("ffmpeg") || ProcessRunner.Has("wf-recorder");

    public Task StartAsync(SKRectI region, RockshotConfig.RecordingSection options, string outputPath)
    {
        if (IsRecording) throw new InvalidOperationException("Already recording.");
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        activeOutputPath = outputPath;
        StartedAt = DateTimeOffset.UtcNow;

        if (options.Output == RecordingOutput.Gif)
        {
            StartGifLoop(region, options, outputPath);
            return Task.CompletedTask;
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
            ffmpegProc = StartProcess("wf-recorder", args);
            return Task.CompletedTask;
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
            if (options.SystemAudio && TryGetDefaultMonitorSource() is { } monitor)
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

            ffmpegProc = StartProcess("ffmpeg", args);
            return Task.CompletedTask;
        }

        // 无 ffmpeg 时仍可退化到 GIF 抓取以保证录制管线不空转
        StartGifLoop(region, options, outputPath);
        return Task.CompletedTask;
    }

    private void StartGifLoop(SKRectI region, RockshotConfig.RecordingSection options, string outputPath)
    {
        gifCts = new CancellationTokenSource();
        var ct = gifCts.Token;
        var fps = Math.Clamp(Math.Min(options.Fps, 15), 5, 15);
        var delayCs = Math.Max(4, (int)Math.Round(100.0 / fps));

        gifTask = Task.Run(async () =>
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
                try { await Task.Delay(delayMs, ct); } catch (OperationCanceledException) { break; }
            }
            enc.Finish();
        }, ct);
    }

    public async Task<string?> StopAsync()
    {
        if (gifCts is not null)
        {
            gifCts.Cancel();
            if (gifTask is not null)
            {
                try { await gifTask; } catch { }
            }
            gifCts.Dispose();
            gifCts = null;
            gifTask = null;
            return activeOutputPath;
        }

        if (ffmpegProc is not null)
        {
            try
            {
                if (!ffmpegProc.HasExited)
                {
                    try
                    {
                        await ffmpegProc.StandardInput.WriteAsync("q");
                        await ffmpegProc.StandardInput.FlushAsync();
                    }
                    catch { }
                    if (!ffmpegProc.WaitForExit(4000))
                        ProcessRunner.TryKill(ffmpegProc);
                }
            }
            finally
            {
                ffmpegProc.Dispose();
                ffmpegProc = null;
            }
        }
        return activeOutputPath;
    }

    public static double ProbeMicLevelRms()
    {
        if (!ProcessRunner.Has("parec")) return 0.0;
        var bytes = ProcessRunner.TryRunBytes("parec", ["--format=s16le", "--rate=16000", "--channels=1", "--latency-msec=40"], 120);
        if (bytes is null || bytes.Length < 64) return 0.0;
        double sum = 0;
        var samples = bytes.Length / 2;
        for (var i = 0; i < samples; i++)
        {
            var s = BitConverter.ToInt16(bytes, i * 2) / 32768.0;
            sum += s * s;
        }
        return Math.Sqrt(sum / Math.Max(1, samples));
    }

    private static string? TryGetDefaultMonitorSource()
    {
        if (!ProcessRunner.Has("pactl")) return null;
        var sink = ProcessRunner.TryRunText("pactl", ["get-default-sink"], 1500)?.Trim();
        return string.IsNullOrEmpty(sink) ? null : sink + ".monitor";
    }

    private static Process StartProcess(string file, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {file}");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { StopAsync().GetAwaiter().GetResult(); } catch { }
    }
}
