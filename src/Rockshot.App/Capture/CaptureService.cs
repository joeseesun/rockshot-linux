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
    bool AltHeld = false);

internal sealed class CaptureService
{
    private readonly Func<bool> showCursor;
    private readonly Func<bool> showMagnifier;
    private readonly Func<bool> showShortcutTips;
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
        Func<bool>? showShortcutTips = null)
    {
        this.showCursor = showCursor;
        this.showMagnifier = showMagnifier;
        this.showShortcutTips = showShortcutTips ?? (() => true);
        this.caps = caps;
        this.clipboard = clipboard;
    }

    public Task<IReadOnlyList<CapturedShot>> FullscreenAsync()
    {
        ChromeVisibilityRequested?.Invoke(false);
        try
        {
            var grabs = LinuxScreenGrabber.GrabAllMonitors(showCursor(), caps);
            var list = grabs.Select(g => new CapturedShot(g.Bitmap, g.Bounds, g.AppName, g.WindowTitle)).ToList();
            return Task.FromResult<IReadOnlyList<CapturedShot>>(list);
        }
        finally
        {
            ChromeVisibilityRequested?.Invoke(true);
        }
    }

    public Task<CapturedShot?> ActiveWindowAsync()
    {
        ChromeVisibilityRequested?.Invoke(false);
        try
        {
            var g = LinuxScreenGrabber.GrabActiveWindow(showCursor(), caps);
            return Task.FromResult<CapturedShot?>(new CapturedShot(g.Bitmap, g.Bounds, g.AppName, g.WindowTitle));
        }
        finally
        {
            ChromeVisibilityRequested?.Invoke(true);
        }
    }

    public Task<CapturedShot?> RepeatAreaAsync()
    {
        if (lastArea is not { Width: > 0, Height: > 0 } rect)
            return AreaAsync();
        ChromeVisibilityRequested?.Invoke(false);
        try
        {
            var g = LinuxScreenGrabber.GrabRegion(rect, showCursor(), caps);
            return Task.FromResult<CapturedShot?>(new CapturedShot(g.Bitmap, rect));
        }
        finally
        {
            ChromeVisibilityRequested?.Invoke(true);
        }
    }

    public async Task<CapturedShot?> AreaAsync(bool colorPickerOnly = false, CaptureTipMode? tipMode = null)
    {
        ChromeVisibilityRequested?.Invoke(false);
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
            ChromeVisibilityRequested?.Invoke(true);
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

    public async Task<CapturedShot?> ScrollingAsync(int maxSteps = 12, CancellationToken ct = default)
    {
        var first = await AreaAsync();
        if (first is null) return null;

        var rect = first.ScreenRect;
        var stitcher = new ScrollStitcher();
        stitcher.Add(ToPixelFrame(first.Image));

        for (var step = 0; step < maxSteps && !ct.IsCancellationRequested; step++)
        {
            if (!clipboard.SendScrollWheelDown(4)) break;
            await Task.Delay(260, ct);
            using var next = LinuxScreenGrabber.GrabRegion(rect, includeCursor: false, caps);
            var added = stitcher.Add(ToPixelFrame(next.Bitmap));
            if (added.Kind is ScrollStepKind.Unchanged or ScrollStepKind.NoMatch or ScrollStepKind.LimitReached) break;
        }

        var stitched = stitcher.Compose();
        first.Image.Dispose();
        return new CapturedShot(FromPixelFrame(stitched), new SKRectI(rect.Left, rect.Top, rect.Left + stitched.Width, rect.Top + stitched.Height));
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
