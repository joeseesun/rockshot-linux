/**
 * [INPUT]: 依赖 Rockshot.Linux（ScreenGrabber/DisplayTopology/ImageCodec/ClipboardBackend）、Rockshot.Core.Capture（ScrollStitcher/AreaSelectionStateMachine）、Capture/SelectionOverlay
 * [OUTPUT]: CapturedShot、CaptureService（Fullscreen/Area/RepeatArea/ActiveWindow/Delayed/Scrolling）
 * [POS]: 截屏流程协调器，管理防重入锁（重复触发快捷键时优雅取消活动选区/倒计时）、后台线程截屏与窗口枚举、最近选区与滚动截图增量拼接。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Capture;
using Rockshot.Core.Platform;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Capture;

internal sealed record CapturedShot(
    SKBitmap Image,
    SKRectI ScreenRect,
    string? AppName = null,
    string? WindowTitle = null,
    bool PinImmediately = false,
    bool AltHeld = false,
    bool AnnotateImmediately = false);

internal sealed class CaptureService
{
    private readonly Func<bool> showCursor;
    private readonly Func<bool> showMagnifier;
    private readonly Func<bool> showShortcutTips;
    private readonly Func<bool> includeRockshot;
    private readonly DisplayCapabilities caps;
    private readonly LinuxClipboardBackend clipboard;
    private int shortcutTipCursor;
    private int captureBusy;
    private SelectionOverlay? activeOverlay;
    private CancellationTokenSource? activeCountdownCts;
    private SKRectI? lastArea;

    public event Action<bool>? ChromeVisibilityRequested;

    public CaptureService(
        Func<bool> showCursor,
        Func<bool> showMagnifier,
        DisplayCapabilities caps,
        LinuxClipboardBackend clipboard,
        Func<bool>? showShortcutTips = null,
        Func<bool>? includeRockshot = null)
    {
        this.showCursor = showCursor;
        this.showMagnifier = showMagnifier;
        this.showShortcutTips = showShortcutTips ?? (() => true);
        this.includeRockshot = includeRockshot ?? (() => false);
        this.caps = caps;
        this.clipboard = clipboard;
    }

    private bool TryBeginCapture()
    {
        if (Interlocked.CompareExchange(ref captureBusy, 1, 0) == 0)
            return true;

        if (activeOverlay is { } overlay)
            Avalonia.Threading.Dispatcher.UIThread.Post(overlay.CancelSelection);
        if (activeCountdownCts is { } cts)
        {
            try { cts.Cancel(); } catch { }
        }
        return false;
    }

    private void EndCapture() => Interlocked.Exchange(ref captureBusy, 0);

    public async Task<IReadOnlyList<CapturedShot>> FullscreenAsync()
    {
        if (!TryBeginCapture()) return [];
        var hideChrome = !includeRockshot();
        var cursor = showCursor();
        if (hideChrome) ChromeVisibilityRequested?.Invoke(false);
        try
        {
            var grabs = await Task.Run(() => LinuxScreenGrabber.GrabAllMonitors(cursor, caps));
            return grabs.Select(g => new CapturedShot(g.Bitmap, g.Bounds, g.AppName, g.WindowTitle)).ToList();
        }
        finally
        {
            if (hideChrome) ChromeVisibilityRequested?.Invoke(true);
            EndCapture();
        }
    }

    public async Task<CapturedShot?> ActiveWindowAsync()
    {
        if (!TryBeginCapture()) return null;
        var hideChrome = !includeRockshot();
        var cursor = showCursor();
        if (hideChrome) ChromeVisibilityRequested?.Invoke(false);
        try
        {
            var g = await Task.Run(() => LinuxScreenGrabber.GrabActiveWindow(cursor, caps));
            return new CapturedShot(g.Bitmap, g.Bounds, g.AppName, g.WindowTitle);
        }
        finally
        {
            if (hideChrome) ChromeVisibilityRequested?.Invoke(true);
            EndCapture();
        }
    }

    public async Task<CapturedShot?> RepeatAreaAsync()
    {
        if (lastArea is not { Width: > 0, Height: > 0 } rect)
            return await AreaAsync();
        if (!TryBeginCapture()) return null;
        var hideChrome = !includeRockshot();
        var cursor = showCursor();
        if (hideChrome) ChromeVisibilityRequested?.Invoke(false);
        try
        {
            var g = await Task.Run(() => LinuxScreenGrabber.GrabRegion(rect, cursor, caps));
            return new CapturedShot(g.Bitmap, rect);
        }
        finally
        {
            if (hideChrome) ChromeVisibilityRequested?.Invoke(true);
            EndCapture();
        }
    }

    public async Task<CapturedShot?> AreaAsync(bool colorPickerOnly = false, CaptureTipMode? tipMode = null)
    {
        if (!TryBeginCapture()) return null;
        try
        {
            return await AreaCoreAsync(colorPickerOnly, tipMode);
        }
        finally
        {
            EndCapture();
        }
    }

    private async Task<CapturedShot?> AreaCoreAsync(bool colorPickerOnly, CaptureTipMode? tipMode)
    {
        var hideChrome = !includeRockshot();
        var cursor = showCursor();
        var magnifier = showMagnifier();
        var tipsEnabled = showShortcutTips();
        if (hideChrome) ChromeVisibilityRequested?.Invoke(false);
        ScreenGrabResult? frozen = null;
        try
        {
            var (grabbed, windows) = await Task.Run(() =>
            {
                var shot = LinuxScreenGrabber.GrabVirtualScreen(cursor, caps);
                var wins = caps.WindowEnumerationSupported ? LinuxDisplayTopology.GetWindows(caps) : [];
                return (shot, wins);
            });
            frozen = grabbed;
            var effectiveTipMode = tipMode ?? (colorPickerOnly ? CaptureTipMode.PickColor : CaptureTipMode.Area);
            var tips = tipsEnabled ? CaptureShortcutTips.TakeNext(effectiveTipMode, ref shortcutTipCursor) : [];
            Func<Task<(SKBitmap Bitmap, IReadOnlyList<WindowRectInfo> Windows)?>> refreeze = () => Task.Run<(SKBitmap Bitmap, IReadOnlyList<WindowRectInfo> Windows)?>(() =>
            {
                try
                {
                    var nextGrab = LinuxScreenGrabber.GrabVirtualScreen(cursor, caps);
                    var nextWindows = caps.WindowEnumerationSupported ? LinuxDisplayTopology.GetWindows(caps) : [];
                    return (nextGrab.Bitmap, nextWindows);
                }
                catch
                {
                    return null;
                }
            });
            var overlay = new SelectionOverlay(frozen.Bitmap, windows, magnifier, colorPickerOnly, hex =>
            {
                clipboard.WriteText(hex);
            }, tips, colorPickerOnly ? null : refreeze);

            activeOverlay = overlay;
            SelectionResult? result;
            try
            {
                result = await overlay.RunSelectionAsync();
            }
            finally
            {
                if (ReferenceEquals(activeOverlay, overlay))
                    activeOverlay = null;
            }

            if (result is null)
                return null;

            lastArea = result.Rect;
            var sourceBitmap = result.FinalBitmap ?? frozen.Bitmap;
            var cropped = ImageCodec.Crop(sourceBitmap, result.Rect);
            if (!ReferenceEquals(sourceBitmap, frozen.Bitmap))
            {
                sourceBitmap.Dispose();
            }
            return new CapturedShot(cropped, result.Rect, PinImmediately: result.PinImmediately, AltHeld: result.AltHeld);
        }
        finally
        {
            frozen?.Dispose();
            if (hideChrome) ChromeVisibilityRequested?.Invoke(true);
        }
    }

    public async Task<CapturedShot?> DelayedAsync(int seconds)
    {
        if (!TryBeginCapture()) return null;
        try
        {
            var secs = Math.Clamp(seconds, 1, 60);
            var label = new TextBlock
            {
                Text = secs.ToString(),
                FontSize = 48,
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var countdown = new Window
            {
                SystemDecorations = SystemDecorations.None,
                Topmost = true,
                Width = 110,
                Height = 110,
                CanResize = false,
                ShowInTaskbar = false,
                Background = Brushes.Transparent,
                TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(220, 15, 23, 42)),
                    CornerRadius = new CornerRadius(24),
                    Child = label,
                },
            };

            using var cts = new CancellationTokenSource();
            activeCountdownCts = cts;
            countdown.Show();
            try
            {
                for (var i = secs; i >= 1; i--)
                {
                    label.Text = i.ToString();
                    await Task.Delay(1000, cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            finally
            {
                if (ReferenceEquals(activeCountdownCts, cts))
                    activeCountdownCts = null;
                countdown.Close();
            }
            return await AreaCoreAsync(colorPickerOnly: false, tipMode: null);
        }
        finally
        {
            EndCapture();
        }
    }

    public async Task<CapturedShot?> ScrollingAsync(CancellationToken ct = default)
    {
        var first = await AreaAsync();
        if (first is null) return null;

        var rect = first.ScreenRect;
        var stitcher = new ScrollStitcher();
        stitcher.Add(ToPixelFrame(first.Image));

        var hud = new ScrollingCaptureHud(stitcher.Width, stitcher.Height);
        var decision = new TaskCompletionSource<ScrollCaptureAction>(TaskCreationOptions.RunContinuationsAsynchronously);
        var autoScrolling = false;
        var consecutiveUnchanged = 0;

        hud.AutoScrollToggleRequested += () =>
        {
            autoScrolling = !autoScrolling;
            consecutiveUnchanged = 0;
            hud.SetAutoScrolling(autoScrolling);
        };
        hud.Completed += action => decision.TrySetResult(action);
        hud.Closed += (_, _) => decision.TrySetResult(ScrollCaptureAction.Cancel);

        hud.Show();
        hud.PositionNear(rect);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var loopTask = Task.Run(async () =>
        {
            while (!linked.IsCancellationRequested && !decision.Task.IsCompleted)
            {
                try
                {
                    if (autoScrolling)
                    {
                        var (hx, hy, hw, hh) = await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(hud.GetPhysicalBounds);
                        var (sx, sy) = ScrollCaptureRules.ComputeSafeScrollTarget(
                            rect.Left, rect.Top, rect.Width, rect.Height, hx, hy, hw, hh);
                        if (!clipboard.SendScrollWheelDownAt(sx, sy, clicks: 4))
                        {
                            autoScrolling = false;
                            Avalonia.Threading.Dispatcher.UIThread.Post(() => hud.SetAutoScrolling(false));
                        }
                        await Task.Delay(260, linked.Token);
                    }
                    else
                    {
                        await Task.Delay(180, linked.Token);
                    }

                    using var next = LinuxScreenGrabber.GrabRegion(rect, includeCursor: false, caps);
                    var added = stitcher.Add(ToPixelFrame(next.Bitmap));
                    if (added.Kind == ScrollStepKind.Appended)
                    {
                        consecutiveUnchanged = 0;
                        var w = stitcher.Width;
                        var h = stitcher.Height;
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => hud.UpdateReadout(w, h));
                    }
                    else if (added.Kind == ScrollStepKind.Unchanged)
                    {
                        consecutiveUnchanged++;
                    }

                    if (autoScrolling && ScrollCaptureRules.ShouldStopAutoScroll(added.Kind, consecutiveUnchanged))
                    {
                        autoScrolling = false;
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => hud.SetAutoScrolling(false));
                    }
                    if (added.Kind == ScrollStepKind.LimitReached)
                    {
                        var w = stitcher.Width;
                        var h = stitcher.Height;
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => hud.UpdateReadout(w, h));
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Warn($"Scrolling capture step failed: {ex.Message}");
                    await Task.Delay(200, linked.Token);
                }
            }
        }, linked.Token);

        var action = await decision.Task;
        linked.Cancel();
        try { await loopTask; } catch { }
        try { hud.Close(); } catch { }

        first.Image.Dispose();
        if (action == ScrollCaptureAction.Cancel) return null;

        var stitched = stitcher.Compose();
        return new CapturedShot(
            FromPixelFrame(stitched),
            new SKRectI(rect.Left, rect.Top, rect.Left + stitched.Width, rect.Top + stitched.Height),
            AnnotateImmediately: action == ScrollCaptureAction.FinishAndAnnotate);
    }

    public static PixelFrame ToPixelFrame(SKBitmap bmp)
    {
        var pixels = bmp.Pixels;
        var bgra = new byte[bmp.Width * bmp.Height * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            var o = i * 4;
            bgra[o] = pixels[i].Blue;
            bgra[o + 1] = pixels[i].Green;
            bgra[o + 2] = pixels[i].Red;
            bgra[o + 3] = pixels[i].Alpha;
        }
        return new PixelFrame(bmp.Width, bmp.Height, bgra);
    }

    public static SKBitmap FromPixelFrame(PixelFrame frame)
    {
        var bmp = new SKBitmap(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var px = new SKColor[frame.Width * frame.Height];
        for (var i = 0; i < px.Length; i++)
        {
            var o = i * 4;
            px[i] = new SKColor(frame.Bgra[o + 2], frame.Bgra[o + 1], frame.Bgra[o], frame.Bgra[o + 3]);
        }
        bmp.Pixels = px;
        return bmp;
    }
}
