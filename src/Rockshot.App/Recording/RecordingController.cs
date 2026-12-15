/**
 * [INPUT]: 依赖 Rockshot.Linux.LinuxMediaRecorder、Rockshot.Core.Media（RecordingGuards/RecordingMath）、Capture/CaptureService、Shell/AppServices
 * [OUTPUT]: RecordingController（录屏起停、倒计时、麦克风电平与 5 秒静音提醒、一键重录/丢弃保护、录制历史入库）
 * [POS]: 录屏业务编排与防翻车护栏控制器。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.App.Theme;
using Rockshot.Core.Capture;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Media;
using Rockshot.Core.Storage;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Recording;

internal sealed class RecordingController : IDisposable
{
    private readonly AppServices services;
    private readonly CaptureService capture;
    private readonly Action<string, string> notify;
    private readonly LinuxMediaRecorder recorder;

    private Window? bar;
    private TextBlock? timerLabel;
    private TextBlock? guardLabel;
    private DispatcherTimer? tickTimer;
    private MutedMicGuard? micGuard;
    private int micProbeInFlight;
    private readonly InlineDiscardGuard discardGuard = new();
    private SKRectI lastRegion;

    public bool IsRecording => recorder.IsRecording;

    public RecordingController(AppServices services, CaptureService capture, Action<string, string> notify)
    {
        this.services = services;
        this.capture = capture;
        this.notify = notify;
        recorder = new LinuxMediaRecorder(services.Capabilities);
    }

    public async Task ToggleAsync()
    {
        if (IsRecording)
        {
            await StopAsync();
            return;
        }
        var regionShot = await capture.AreaAsync();
        if (regionShot is null) return;
        var region = regionShot.ScreenRect;
        regionShot.Image.Dispose();
        await StartRegionAsync(region);
    }

    public async Task StartRegionAsync(SKRectI region)
    {
        lastRegion = region;
        var cfg = services.Config.Recording;
        var ext = cfg.Output == RecordingOutput.Gif ? "gif" : "mp4";
        var dir = AppPaths.ExpandHome(services.Config.General.ExportLocation);
        Directory.CreateDirectory(dir);
        var dest = CaptureNaming.Resolve(dir, cfg.Template, CaptureKind.Recording, DateTime.Now, new NamingContext(), ext);

        if (cfg.CountdownSeconds > 0)
            await Task.Delay(Math.Min(cfg.CountdownSeconds, 3) * 1000);

        await recorder.StartAsync(region, cfg, dest);
        micGuard = cfg.Microphone ? new MutedMicGuard() : null;
        micGuard?.Start(0);
        ShowControlBar();
    }

    public async Task<string?> StopAsync(bool discard = false)
    {
        tickTimer?.Stop();
        tickTimer = null;
        bar?.Close();
        bar = null;

        var path = await recorder.StopAsync();
        if (path is null || !File.Exists(path)) return null;

        if (discard)
        {
            try { File.Delete(path); } catch { }
            notify("Rockshot", "Recording discarded.");
            return null;
        }

        var fi = new FileInfo(path);
        services.Library.RecordCapture(new CaptureRecord
        {
            Id = Guid.NewGuid(),
            FilePath = path,
            CaptureType = CaptureType.Video,
            CapturedAt = DateTimeOffset.UtcNow,
            Width = lastRegion.Width,
            Height = lastRegion.Height,
            ByteSize = fi.Length,
        });
        notify("Rockshot", $"Recording saved: {Path.GetFileName(path)}");
        return path;
    }

    private void ShowControlBar()
    {
        timerLabel = new TextBlock { Text = "● 00:00", FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BDanger, VerticalAlignment = VerticalAlignment.Center };
        guardLabel = new TextBlock { Text = "", FontSize = 11.5, Foreground = Palette.BWarning, VerticalAlignment = VerticalAlignment.Center };

        bar = new Window
        {
            Title = "Rockshot Recording",
            SystemDecorations = SystemDecorations.None,
            Topmost = true,
            CanResize = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Content = new Border
            {
                Background = Palette.BCardBg,
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(99),
                Padding = new Thickness(14, 8),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children =
                    {
                        timerLabel,
                        guardLabel,
                        UiKit.ActionButton("Stop", () => _ = StopAsync(), primary: true, height: 26),
                        UiKit.ActionButton("Restart", async () => { await StopAsync(discard: true); await StartRegionAsync(lastRegion); }, height: 26),
                        UiKit.ActionButton("Discard", () =>
                        {
                            var elapsed = (DateTimeOffset.UtcNow - recorder.StartedAt).TotalSeconds;
                            var decision = discardGuard.Tap(DiscardAction.Delete, (int)elapsed, elapsed);
                            if (decision == DiscardDecision.Armed)
                            {
                                guardLabel.Text = "Click Discard again to confirm";
                                return;
                            }
                            _ = StopAsync(discard: true);
                        }, height: 26),
                    },
                },
            },
        };
        bar.Show();

        tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tickTimer.Tick += (_, _) =>
        {
            var elapsed = DateTimeOffset.UtcNow - recorder.StartedAt;
            timerLabel.Text = $"● {elapsed:mm\\:ss}";
            if (micGuard is { } activeGuard && Interlocked.CompareExchange(ref micProbeInFlight, 1, 0) == 0)
            {
                _ = SampleMicLevelAsync(activeGuard);
            }
        };
        tickTimer.Start();
    }

    private async Task SampleMicLevelAsync(MutedMicGuard activeGuard)
    {
        try
        {
            var rms = await Task.Run(() => LinuxMediaRecorder.ProbeMicLevelRmsAsync());
            if (bar is null || guardLabel is null || !ReferenceEquals(micGuard, activeGuard)) return;
            var elapsed = (DateTimeOffset.UtcNow - recorder.StartedAt).TotalSeconds;
            var dbfs = MicLevel.Dbfs((float)rms);
            activeGuard.Record(dbfs, elapsed);
            activeGuard.EvaluateElapsed(elapsed);
            guardLabel.Text = activeGuard.IsWarningVisible ? "Mic appears muted" : "";
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref micProbeInFlight, 0);
        }
    }

    public void Dispose()
    {
        tickTimer?.Stop();
        recorder.Dispose();
    }
}
