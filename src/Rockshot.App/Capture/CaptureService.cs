/**
 * [INPUT]: 依赖 Rockshot.Linux（ScreenGrabber/DisplayTopology/ImageCodec/ClipboardBackend）、Rockshot.Core.Capture（ScrollStitcher/AreaSelectionStateMachine）、Capture/SelectionOverlay
 * [OUTPUT]: CapturedShot、CaptureService（Fullscreen/Area/RepeatArea/ActiveWindow/Delayed/Scrolling/PickColor）
 * [POS]: 截屏流程协调器，管理最近选区、延时倒计时与滚动截图增量拼接。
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

    public Task<IReadOnlyList<CapturedShot>> FullscreenAsync()
    {
        var hideChrome = !includeRockshot();
        if (hideChrome) ChromeVisibilityRequested?.Invoke(false);
        try
        {
            var grabs = LinuxScreenGrabber.GrabAllMonitors(showCursor(), caps);
            var list = grabs.Select(g => new CapturedShot(g.Bitmap, g.Bounds, g.AppName, g.WindowTitle)).ToList();
            return Task.FromResult<IReadOnlyList<CapturedShot>>(list);
        }
        finally
        {
            if (hideChrome) ChromeVisibilityRequested?.Invoke(true);
        }
    }

    public Task<CapturedShot?> ActiveWindowAsync()
    {
        var hideChrome = !includeRockshot();
        if (hideChrome) ChromeVisibilityRequested?.Invoke(false);
        try
        {
            var g = LinuxScreenGrabber.GrabActiveWindow(showCursor(), caps);
            return Task.FromResult<CapturedShot?>(new CapturedShot(g.Bitmap, g.Bounds, g.AppName, g.WindowTitle));
        }
        finally
        {
            if (hideChrome) ChromeVisibilityRequested?.Invoke(true);
        }
    }

    public Task<CapturedShot?> RepeatAreaAsync()
    {
        if (lastArea is not { Width: > 0, Height: > 0 } rect)
            return AreaAsync();
        var hideChrome = !includeRockshot();
        if (hideChrome) ChromeVisibilityRequested?.Invoke(false);
        try
        {
            var g = LinuxScreenGrabber.GrabRegion(rect, showCursor(), caps);
            return Task.FromResult<CapturedShot?>(new CapturedShot(g.Bitmap, rect));
        }
        finally
        {
            if (hideChrome) ChromeVisibilityRequested?.Invoke(true);
        }
    }

    public async Task<CapturedShot?> AreaAsync(bool colorPickerOnly = false, CaptureTipMode? tipMode = null)
    {
        var hideChrome = !includeRockshot();
        if (hideChrome) ChromeVisibilityRequested?.Invoke(false);
        try
        {
            var frozen = LinuxScreenGrabber.GrabVirtualScreen(showCursor(), caps);
            var windows = caps.WindowEnumerationSupported ? LinuxDisplayTopology.GetWindows(caps) : [];
            var effectiveTipMode = tipMode ?? (colorPickerOnly ? CaptureTipMode.PickColor : CaptureTipMode.Area);
            var tips = showShortcutTips() ? CaptureShortcutTips.TakeNext(effectiveTipMode, ref shortcutTipCursor) : [];
            Func<(SKBitmap Bitmap, IReadOnlyList<WindowRectInfo> Windows)?> refreeze = () =>
            {
                try
                {
                    var nextGrab = LinuxScreenGrabber.GrabVirtualScreen(showCursor(), caps);
                    var nextWindows = caps.WindowEnumerationSupported ? LinuxDisplayTopology.GetWindows(caps) : [];
                    return (nextGrab.Bitmap, nextWindows);
                }
                catch
                {
                    return null;
                }
            };
            var overlay = new SelectionOverlay(frozen.Bitmap, windows, showMagnifier(), colorPickerOnly, hex =>
            {
                clipboard.WriteText(hex);
            }, tips, colorPickerOnly ? null : refreeze);
            var result = await overlay.RunSelectionAsync();
            if (result is null)
            {
                frozen.Dispose();
                return null;
            }
            lastArea = result.Rect;
            var sourceBitmap = result.FinalBitmap ?? frozen.Bitmap;
            var cropped = ImageCodec.Crop(sourceBitmap, result.Rect);
            if (!ReferenceEquals(sourceBitmap, frozen.Bitmap))
            {
                sourceBitmap.Dispose();
            }
            frozen.Dispose();
            return new CapturedShot(cropped, result.Rect, PinImmediately: result.PinImmediately, AltHeld: result.AltHeld);
        }
        finally
        {
            if (hideChrome) ChromeVisibilityRequested?.Invoke(true);
        }
    }

    public async Task<CapturedShot?> DelayedAsync(int seconds)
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
        countdown.Show();
        try
        {
            for (var i = secs; i >= 1; i--)
            {
                label.Text = i.ToString();
                await Task.Delay(1000);
            }
        }
        finally
        {
            countdown.Close();
        }
        return await AreaAsync();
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
