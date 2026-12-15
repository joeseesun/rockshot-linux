/**
 * [INPUT]: 依赖 SkiaSharp、Avalonia、Rockshot.Core.Capture.SelectionOverlayMath、Rockshot.Linux.WindowRectInfo
 * [OUTPUT]: SelectionResult、SelectionOverlay（冻结全屏选区窗口：双对比十字引导线、8x 放大镜、窗口吸附、异步重冻、CancelSelection、C/X/Space/T 快捷键）
 * [POS]: 遵循 CROSS_PLATFORM.md 第 8 节「选区光标与放大镜视觉契约」：无色相中心框、±18dip 呼吸间隙与双对比准星。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Capture;

internal sealed record SelectionResult(SKRectI Rect, bool PinImmediately = false, SKBitmap? FinalBitmap = null, bool AltHeld = false);

internal sealed class SelectionOverlay : Window
{
    private SKBitmap frozen;
    private SKBitmap? refrozenOwned;
    private Bitmap frozenAvalonia;
    private IReadOnlyList<WindowRectInfo> windows;
    private readonly bool showMagnifier;
    private readonly bool colorPickerOnly;
    private readonly Action<string> onCopyColor;
    private readonly IReadOnlyList<CaptureShortcutTip> shortcutTips;
    private readonly Func<Task<(SKBitmap Bitmap, IReadOnlyList<WindowRectInfo> Windows)?>>? onRefreeze;
    private readonly TaskCompletionSource<SelectionResult?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly OverlayCanvas canvas;
    private bool refreezing;
    private bool completed;
    private bool altKeyDown;

    public SelectionOverlay(
        SKBitmap frozen,
        IReadOnlyList<WindowRectInfo> windows,
        bool showMagnifier,
        bool colorPickerOnly,
        Action<string> onCopyColor,
        IReadOnlyList<CaptureShortcutTip>? shortcutTips = null,
        Func<Task<(SKBitmap Bitmap, IReadOnlyList<WindowRectInfo> Windows)?>>? onRefreeze = null)
    {
        this.frozen = frozen;
        this.frozenAvalonia = SkiaAvaloniaBridge.ToAvaloniaBitmap(frozen);
        this.windows = windows;
        this.showMagnifier = showMagnifier;
        this.colorPickerOnly = colorPickerOnly;
        this.onCopyColor = onCopyColor;
        this.shortcutTips = shortcutTips ?? [];
        this.onRefreeze = onRefreeze;

        Title = "Rockshot Selection";
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        WindowState = WindowState.FullScreen;
        Cursor = new Cursor(StandardCursorType.Cross);
        Background = Brushes.Black;

        canvas = new OverlayCanvas(this);
        Content = canvas;

        KeyDown += OnOverlayKeyDown;
        Closed += (_, _) =>
        {
            tcs.TrySetResult(null);
            frozenAvalonia.Dispose();
            if (!completed)
            {
                refrozenOwned?.Dispose();
                refrozenOwned = null;
            }
        };
    }

    public Task<SelectionResult?> RunSelectionAsync()
    {
        Show();
        Activate();
        return tcs.Task;
    }

    public void CancelSelection()
    {
        tcs.TrySetResult(null);
        Close();
    }

    public void CompleteForTest(SKRectI rect)
    {
        tcs.TrySetResult(new SelectionResult(rect));
        Close();
    }

    private void OnOverlayKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftAlt or Key.RightAlt)
            altKeyDown = true;
        if (refreezing) return;
        switch (e.Key)
        {
            case Key.Escape:
                tcs.TrySetResult(null);
                Close();
                e.Handled = true;
                break;
            case Key.A when !colorPickerOnly && !canvas.IsDragging:
                canvas.SetWindowOnlyMode(!canvas.WindowOnlyMode);
                e.Handled = true;
                break;
            case Key.F when !colorPickerOnly && !canvas.IsDragging && onRefreeze is not null:
                _ = RefreezeAsync();
                e.Handled = true;
                break;
            case Key.X:
                canvas.UseRgbFormat = !canvas.UseRgbFormat;
                canvas.InvalidateVisual();
                e.Handled = true;
                break;
            case Key.C:
                onCopyColor(canvas.CurrentColorText());
                if (colorPickerOnly) { tcs.TrySetResult(null); Close(); }
                e.Handled = true;
                break;
            case Key.Space:
                if (canvas.IsDragging)
                {
                    canvas.SpaceMoving = true;
                }
                else if (!colorPickerOnly)
                {
                    canvas.SetWindowOnlyMode(!canvas.WindowOnlyMode);
                }
                e.Handled = true;
                break;
            case Key.T when canvas.HasSelection:
                CommitSelection(pin: true, altHeld: IsAltActive(e.KeyModifiers));
                e.Handled = true;
                break;
            case Key.Enter when canvas.HasSelection:
                CommitSelection(pin: false, altHeld: IsAltActive(e.KeyModifiers));
                e.Handled = true;
                break;
        }
    }

    internal async Task RefreezeAsync()
    {
        if (refreezing || onRefreeze is null || colorPickerOnly) return;
        refreezing = true;
        try
        {
            Opacity = 0;
            await Task.Delay(120);
            var next = await onRefreeze();
            if (next is { Bitmap: not null } captured)
            {
                var oldOwned = refrozenOwned;
                var oldAvalonia = frozenAvalonia;
                frozen = captured.Bitmap;
                refrozenOwned = captured.Bitmap;
                frozenAvalonia = SkiaAvaloniaBridge.ToAvaloniaBitmap(captured.Bitmap);
                windows = captured.Windows;
                oldAvalonia.Dispose();
                oldOwned?.Dispose();
                canvas.RefreshHoverAfterRefreeze();
            }
        }
        finally
        {
            Opacity = 1;
            Activate();
            refreezing = false;
            canvas.InvalidateVisual();
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space) canvas.SpaceMoving = false;
        if (e.Key is Key.LeftAlt or Key.RightAlt) altKeyDown = false;
    }

    private bool IsAltActive(KeyModifiers modifiers) => altKeyDown || modifiers.HasFlag(KeyModifiers.Alt);

    private void CommitSelection(bool pin, bool altHeld)
    {
        var r = canvas.SelectionInBitmapPixels();
        if (r.Width < 2 || r.Height < 2) return;
        completed = true;
        tcs.TrySetResult(new SelectionResult(r, pin, refrozenOwned, altHeld));
        Close();
    }

    private enum ModePillAction
    {
        None,
        Region,
        Window,
        Refreeze,
    }

    private sealed class OverlayCanvas : Control
    {
        private readonly SelectionOverlay owner;
        private Point cursorPos = new(240, 200);
        private Point dragStart;
        private Point dragEnd;
        private Point lastDragPos;
        private bool dragging;
        private Rect? hoveredWindow;
        private Rect pillBounds;
        private Rect regionPillRect;
        private Rect windowPillRect;
        private Rect refreezePillRect;
        private ModePillAction hoveredPill = ModePillAction.None;
        private ModePillAction pressedPill = ModePillAction.None;

        public bool UseRgbFormat { get; set; }
        public bool SpaceMoving { get; set; }
        public bool WindowOnlyMode { get; private set; }
        public bool IsDragging => dragging;
        public bool HasSelection => Math.Abs(dragEnd.X - dragStart.X) > 3 && Math.Abs(dragEnd.Y - dragStart.Y) > 3;

        public void SetWindowOnlyMode(bool enabled)
        {
            if (dragging || WindowOnlyMode == enabled) return;
            WindowOnlyMode = enabled;
            UpdateHoveredWindow(cursorPos);
            InvalidateVisual();
        }

        public void RefreshHoverAfterRefreeze()
        {
            UpdateHoveredWindow(cursorPos);
        }

        public OverlayCanvas(SelectionOverlay owner)
        {
            this.owner = owner;
            ClipToBounds = true;
        }

        private ModePillAction HitTestModePill(Point pt)
        {
            if (dragging || owner.colorPickerOnly || pillBounds.Width <= 0 || !pillBounds.Contains(pt))
                return ModePillAction.None;
            if (regionPillRect.Contains(pt)) return ModePillAction.Region;
            if (windowPillRect.Contains(pt)) return ModePillAction.Window;
            if (refreezePillRect.Width > 0 && refreezePillRect.Contains(pt)) return ModePillAction.Refreeze;
            return ModePillAction.None;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            var pt = e.GetPosition(this);
            if (dragging)
            {
                if (SpaceMoving)
                {
                    var dx = pt.X - lastDragPos.X;
                    var dy = pt.Y - lastDragPos.Y;
                    dragStart = new Point(dragStart.X + dx, dragStart.Y + dy);
                    dragEnd = new Point(dragEnd.X + dx, dragEnd.Y + dy);
                }
                else
                {
                    dragEnd = pt;
                }
                lastDragPos = pt;
            }
            else
            {
                hoveredPill = HitTestModePill(pt);
                if (hoveredPill != ModePillAction.None)
                {
                    owner.Cursor = new Cursor(StandardCursorType.Hand);
                }
                else
                {
                    Rect? activeRect = HasSelection
                        ? new Rect(
                            Math.Min(dragStart.X, dragEnd.X),
                            Math.Min(dragStart.Y, dragEnd.Y),
                            Math.Abs(dragEnd.X - dragStart.X),
                            Math.Abs(dragEnd.Y - dragStart.Y))
                        : hoveredWindow;
                    var zone = activeRect is { Width: > 1, Height: > 1 } ar
                        ? SelectionOverlayMath.HitTestResizeZone(ar.X, ar.Y, ar.Width, ar.Height, pt.X, pt.Y)
                        : SelectionResizeZone.None;
                    owner.Cursor = zone switch
                    {
                        SelectionResizeZone.TopLeft => new Cursor(StandardCursorType.TopLeftCorner),
                        SelectionResizeZone.TopRight => new Cursor(StandardCursorType.TopRightCorner),
                        SelectionResizeZone.BottomLeft => new Cursor(StandardCursorType.BottomLeftCorner),
                        SelectionResizeZone.BottomRight => new Cursor(StandardCursorType.BottomRightCorner),
                        SelectionResizeZone.Top => new Cursor(StandardCursorType.TopSide),
                        SelectionResizeZone.Bottom => new Cursor(StandardCursorType.BottomSide),
                        SelectionResizeZone.Left => new Cursor(StandardCursorType.LeftSide),
                        SelectionResizeZone.Right => new Cursor(StandardCursorType.RightSide),
                        _ => new Cursor(StandardCursorType.Cross),
                    };
                }
                UpdateHoveredWindow(pt);
            }
            cursorPos = pt;
            InvalidateVisual();
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            {
                owner.tcs.TrySetResult(null);
                owner.Close();
                return;
            }
            var pt = e.GetPosition(this);
            cursorPos = pt;
            var pillHit = HitTestModePill(pt);
            if (pillHit != ModePillAction.None)
            {
                pressedPill = pillHit;
                InvalidateVisual();
                return;
            }
            if (owner.colorPickerOnly)
            {
                owner.onCopyColor(CurrentColorText());
                owner.tcs.TrySetResult(null);
                owner.Close();
                return;
            }
            if (WindowOnlyMode)
            {
                UpdateHoveredWindow(pt);
                if (hoveredWindow is { Width: > 10, Height: > 10 } hw)
                {
                    dragStart = hw.TopLeft;
                    dragEnd = hw.BottomRight;
                    owner.CommitSelection(pin: false, altHeld: owner.IsAltActive(e.KeyModifiers));
                }
                return;
            }
            dragging = true;
            hoveredPill = ModePillAction.None;
            pressedPill = ModePillAction.None;
            dragStart = pt;
            dragEnd = pt;
            lastDragPos = pt;
            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            var pt = e.GetPosition(this);
            if (pressedPill != ModePillAction.None)
            {
                var action = pressedPill;
                pressedPill = ModePillAction.None;
                if (HitTestModePill(pt) == action)
                {
                    switch (action)
                    {
                        case ModePillAction.Region:
                            SetWindowOnlyMode(false);
                            break;
                        case ModePillAction.Window:
                            SetWindowOnlyMode(true);
                            break;
                        case ModePillAction.Refreeze:
                            _ = owner.RefreezeAsync();
                            break;
                    }
                }
                else
                {
                    InvalidateVisual();
                }
                return;
            }
            if (!dragging) return;
            dragging = false;
            dragEnd = pt;
            if (!HasSelection && hoveredWindow is { Width: > 10, Height: > 10 } hw)
            {
                dragStart = hw.TopLeft;
                dragEnd = hw.BottomRight;
            }
            if (HasSelection) owner.CommitSelection(pin: false, altHeld: owner.IsAltActive(e.KeyModifiers));
            else InvalidateVisual();
        }

        private void UpdateHoveredWindow(Point pt)
        {
            hoveredWindow = null;
            if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
            var sx = owner.frozen.Width / Bounds.Width;
            var sy = owner.frozen.Height / Bounds.Height;
            var bx = (int)(pt.X * sx);
            var by = (int)(pt.Y * sy);
            foreach (var w in owner.windows)
            {
                if (w.Bounds.Contains(bx, by))
                {
                    hoveredWindow = new Rect(w.Bounds.Left / sx, w.Bounds.Top / sy, w.Bounds.Width / sx, w.Bounds.Height / sy);
                    break;
                }
            }
        }

        public SKRectI SelectionInBitmapPixels()
        {
            var w = Math.Max(1.0, Bounds.Width);
            var h = Math.Max(1.0, Bounds.Height);
            var sx = owner.frozen.Width / w;
            var sy = owner.frozen.Height / h;
            var x0 = (int)Math.Round(Math.Min(dragStart.X, dragEnd.X) * sx);
            var y0 = (int)Math.Round(Math.Min(dragStart.Y, dragEnd.Y) * sy);
            var x1 = (int)Math.Round(Math.Max(dragStart.X, dragEnd.X) * sx);
            var y1 = (int)Math.Round(Math.Max(dragStart.Y, dragEnd.Y) * sy);
            return new SKRectI(
                Math.Clamp(x0, 0, owner.frozen.Width),
                Math.Clamp(y0, 0, owner.frozen.Height),
                Math.Clamp(x1, 0, owner.frozen.Width),
                Math.Clamp(y1, 0, owner.frozen.Height));
        }

        public string CurrentColorText()
        {
            var c = SamplePixelAtCursor();
            return UseRgbFormat ? $"rgb({c.Red}, {c.Green}, {c.Blue})" : $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}";
        }

        private SKColor SamplePixelAtCursor()
        {
            var w = Math.Max(1.0, Bounds.Width);
            var h = Math.Max(1.0, Bounds.Height);
            var x = Math.Clamp((int)Math.Round(cursorPos.X * owner.frozen.Width / w), 0, owner.frozen.Width - 1);
            var y = Math.Clamp((int)Math.Round(cursorPos.Y * owner.frozen.Height / h), 0, owner.frozen.Height - 1);
            return owner.frozen.GetPixel(x, y);
        }

        public override void Render(DrawingContext ctx)
        {
            var full = new Rect(Bounds.Size);
            if (full.Width <= 0 || full.Height <= 0) return;

            ctx.DrawImage(owner.frozenAvalonia, full);
            var dim = new SolidColorBrush(Color.FromArgb(105, 0, 0, 0));

            Rect? sel = HasSelection
                ? new Rect(
                    Math.Min(dragStart.X, dragEnd.X),
                    Math.Min(dragStart.Y, dragEnd.Y),
                    Math.Abs(dragEnd.X - dragStart.X),
                    Math.Abs(dragEnd.Y - dragStart.Y))
                : hoveredWindow;

            if (sel is { Width: > 1, Height: > 1 } r)
            {
                ctx.FillRectangle(dim, new Rect(0, 0, full.Width, r.Top));
                ctx.FillRectangle(dim, new Rect(0, r.Bottom, full.Width, Math.Max(0, full.Height - r.Bottom)));
                ctx.FillRectangle(dim, new Rect(0, r.Top, r.Left, r.Height));
                ctx.FillRectangle(dim, new Rect(r.Right, r.Top, Math.Max(0, full.Width - r.Right), r.Height));

                // 双对比选区框（窗口模式叠加高亮提示描边）
                if (WindowOnlyMode && !HasSelection)
                {
                    ctx.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(230, 56, 189, 248)), 2.5), r);
                }
                else
                {
                    ctx.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), 2.4), r);
                    ctx.DrawRectangle(new Pen(Brushes.White, 1.2), r);
                }

                var pxRect = SelectionInBitmapPixels();
                DrawPill(ctx, $"{pxRect.Width} × {pxRect.Height}", new Point(r.Left, Math.Max(8, r.Top - 28)));
            }
            else
            {
                ctx.FillRectangle(dim, full);
                DrawOpticalGuides(ctx, full, cursorPos);
            }

            if (owner.showMagnifier && hoveredPill == ModePillAction.None)
                DrawMagnifier(ctx, full, cursorPos);

            Rect? tipsRect = null;
            if (!dragging && owner.shortcutTips.Count > 0)
                tipsRect = DrawShortcutTipsPill(ctx, full, owner.shortcutTips);

            if (!dragging && !owner.colorPickerOnly)
                DrawModeControlPill(ctx, full, tipsRect);
            else
                pillBounds = default;
        }

        /// <summary>CROSS_PLATFORM.md 第 8 节：全屏双对比引导线，光标周围保留 ±18dip 呼吸空窗。</summary>
        private static void DrawOpticalGuides(DrawingContext ctx, Rect full, Point pt)
        {
            const double gap = 18.0;
            var darkPen = new Pen(new SolidColorBrush(Color.FromArgb(72, 0, 0, 0)), 1.5);
            var lightPen = new Pen(new SolidColorBrush(Color.FromArgb(166, 255, 255, 255)), 0.75);

            void DualLine(Point a, Point b)
            {
                ctx.DrawLine(darkPen, a, b);
                ctx.DrawLine(lightPen, a, b);
            }

            if (pt.X - gap > 0) DualLine(new Point(0, pt.Y), new Point(pt.X - gap, pt.Y));
            if (pt.X + gap < full.Width) DualLine(new Point(pt.X + gap, pt.Y), new Point(full.Width, pt.Y));
            if (pt.Y - gap > 0) DualLine(new Point(pt.X, 0), new Point(pt.X, pt.Y - gap));
            if (pt.Y + gap < full.Height) DualLine(new Point(pt.X, pt.Y + gap), new Point(pt.X, full.Height));
        }

        private void DrawMagnifier(DrawingContext ctx, Rect full, Point pt)
        {
            const int sampleRadius = 7; // 15x15 pixels
            const int cell = 8;         // 8x zoom => 120x120 preview
            const double size = (sampleRadius * 2 + 1) * cell;
            const double boxW = size + 16;
            const double boxH = size + 50;

            var x = pt.X + 24 + boxW > full.Width ? pt.X - 24 - boxW : pt.X + 24;
            var y = pt.Y + 24 + boxH > full.Height ? pt.Y - 24 - boxH : pt.Y + 24;
            var box = new Rect(Math.Max(8, x), Math.Max(8, y), boxW, boxH);

            ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(230, 18, 22, 30)), box, 10f);
            ctx.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), 1), box, 10f);

            var sx = owner.frozen.Width / Math.Max(1.0, full.Width);
            var sy = owner.frozen.Height / Math.Max(1.0, full.Height);
            var cx = Math.Clamp((int)Math.Round(pt.X * sx), 0, owner.frozen.Width - 1);
            var cy = Math.Clamp((int)Math.Round(pt.Y * sy), 0, owner.frozen.Height - 1);

            var gridOrigin = new Point(box.Left + 8, box.Top + 8);
            var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(55, 148, 163, 184)), 0.5);
            for (var dy = -sampleRadius; dy <= sampleRadius; dy++)
            {
                for (var dx = -sampleRadius; dx <= sampleRadius; dx++)
                {
                    var px = Math.Clamp(cx + dx, 0, owner.frozen.Width - 1);
                    var py = Math.Clamp(cy + dy, 0, owner.frozen.Height - 1);
                    var col = owner.frozen.GetPixel(px, py);
                    var r = new Rect(gridOrigin.X + (dx + sampleRadius) * cell, gridOrigin.Y + (dy + sampleRadius) * cell, cell, cell);
                    ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(col.Alpha, col.Red, col.Green, col.Blue)), r);
                    ctx.DrawRectangle(gridPen, r);
                }
            }

            // 无色相双层空心中心像素框，100% 露出目标像素原色
            var centerRect = new Rect(gridOrigin.X + sampleRadius * cell, gridOrigin.Y + sampleRadius * cell, cell, cell);
            ctx.DrawRectangle(new Pen(Brushes.Black, 2.0), centerRect.Inflate(1));
            ctx.DrawRectangle(new Pen(Brushes.White, 1.0), centerRect);

            var centerColor = owner.frozen.GetPixel(cx, cy);
            var label = $"{cx},{cy} · {CurrentColorText()}  [C/X/T]";
            var ft = new FormattedText(
                label,
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Inter, Noto Sans CJK SC"),
                11,
                Brushes.White);
            ctx.DrawText(ft, new Point(box.Left + 10, gridOrigin.Y + size + 10));
        }

        private static void DrawPill(DrawingContext ctx, string text, Point pos)
        {
            var ft = new FormattedText(
                text,
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Inter, Noto Sans CJK SC"),
                12,
                Brushes.White);
            var rect = new Rect(pos.X, pos.Y, ft.Width + 16, ft.Height + 8);
            ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(215, 15, 23, 42)), rect, 6f);
            ctx.DrawText(ft, new Point(rect.X + 8, rect.Y + 4));
        }

        private static Rect DrawShortcutTipsPill(DrawingContext ctx, Rect full, IReadOnlyList<CaptureShortcutTip> tips)
        {
            var typeface = new Typeface("LXGW WenKai, Noto Sans CJK SC, Inter");
            var keyTypeface = new Typeface("Inter, Noto Sans CJK SC", FontStyle.Normal, FontWeight.SemiBold);
            var rows = new List<(FormattedText Key, FormattedText Desc, double KeyW)>(tips.Count);
            double maxRowW = 0;
            const double rowH = 22;
            const double rowGap = 5;

            foreach (var tip in tips)
            {
                var kft = new FormattedText(tip.KeyCap, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, keyTypeface, 11.5, Brushes.White);
                var dft = new FormattedText(L10n.T(tip.LabelKey), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 12, new SolidColorBrush(Color.FromArgb(230, 243, 244, 246)));
                var keyW = kft.Width + 12;
                maxRowW = Math.Max(maxRowW, keyW + 8 + dft.Width);
                rows.Add((kft, dft, keyW));
            }

            var boxW = maxRowW + 24;
            var boxH = rows.Count * rowH + Math.Max(0, rows.Count - 1) * rowGap + 16;
            var box = new Rect(20, Math.Max(20, full.Height - boxH - 24), boxW, boxH);
            ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(204, 17, 24, 39)), box, 10f);
            ctx.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(48, 255, 255, 255)), 1), box, 10f);

            var y = box.Top + 8;
            foreach (var (kft, dft, keyW) in rows)
            {
                var keyRect = new Rect(box.Left + 12, y + 1, keyW, rowH - 2);
                ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), keyRect, 4f);
                ctx.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(69, 255, 255, 255)), 1), keyRect, 4f);
                ctx.DrawText(kft, new Point(keyRect.Left + 6, keyRect.Top + Math.Max(0, (keyRect.Height - kft.Height) / 2)));
                ctx.DrawText(dft, new Point(keyRect.Right + 8, y + Math.Max(0, (rowH - dft.Height) / 2)));
                y += rowH + rowGap;
            }
            return box;
        }

        private void DrawModeControlPill(DrawingContext ctx, Rect full, Rect? tipsRect)
        {
            var labelFace = new Typeface("LXGW WenKai, Noto Sans CJK SC, Inter", FontStyle.Normal, FontWeight.Medium);
            var keyFace = new Typeface("Inter, Noto Sans CJK SC", FontStyle.Normal, FontWeight.SemiBold);
            const double pillH = 38;
            const double padX = 5;
            const double segH = 28;
            const double segPadX = 11;
            const double segGap = 4;

            FormattedText MakeText(string text, Typeface face, double size, IBrush brush) =>
                new(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush);

            var regionLabel = MakeText(L10n.T("overlay.mode.region"), labelFace, 12.5, !WindowOnlyMode ? Brushes.Black : Brushes.White);
            var windowLabel = MakeText(L10n.T("overlay.mode.window"), labelFace, 12.5, WindowOnlyMode ? Brushes.Black : Brushes.White);
            var windowKey = MakeText("A", keyFace, 10.5, WindowOnlyMode ? new SolidColorBrush(Color.FromArgb(190, 15, 23, 42)) : new SolidColorBrush(Color.FromArgb(200, 226, 232, 240)));

            var regionW = regionLabel.Width + segPadX * 2;
            var windowW = windowLabel.Width + 6 + windowKey.Width + 10 + segPadX * 2;

            var hasRefreeze = owner.onRefreeze is not null;
            FormattedText? refreezeLabel = null;
            FormattedText? refreezeKey = null;
            double refreezeW = 0;
            if (hasRefreeze)
            {
                refreezeLabel = MakeText(L10n.T("overlay.mode.refreeze"), labelFace, 12.5, Brushes.White);
                refreezeKey = MakeText("F", keyFace, 10.5, new SolidColorBrush(Color.FromArgb(200, 226, 232, 240)));
                refreezeW = refreezeLabel.Width + 6 + refreezeKey.Width + 10 + segPadX * 2;
            }

            var totalW = padX * 2 + regionW + segGap + windowW + (hasRefreeze ? 13 + refreezeW : 0);
            var pillX = (full.Width - totalW) / 2;
            var pillY = Math.Max(20, full.Height - pillH - 24);
            var candidate = new Rect(pillX, pillY, totalW, pillH);
            if (tipsRect is { } tr && candidate.Intersects(tr.Inflate(10)))
            {
                pillY = Math.Max(20, tr.Top - pillH - 12);
                candidate = new Rect(pillX, pillY, totalW, pillH);
            }
            pillBounds = candidate;

            ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(218, 17, 24, 39)), pillBounds, (float)(pillH / 2));
            ctx.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)), 1), pillBounds, (float)(pillH / 2));

            var segY = pillBounds.Top + (pillH - segH) / 2;
            var x = pillBounds.Left + padX;

            void DrawSegment(Rect rect, bool active, ModePillAction kind, FormattedText label, FormattedText? key)
            {
                IBrush? bg = null;
                if (active)
                {
                    bg = pressedPill == kind
                        ? new SolidColorBrush(Color.FromArgb(220, 241, 245, 249))
                        : Brushes.White;
                }
                else if (pressedPill == kind)
                {
                    bg = new SolidColorBrush(Color.FromArgb(62, 255, 255, 255));
                }
                else if (hoveredPill == kind)
                {
                    bg = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
                }

                if (bg is not null)
                    ctx.FillRectangle(bg, rect, (float)(segH / 2));

                var tx = rect.Left + segPadX;
                ctx.DrawText(label, new Point(tx, rect.Top + Math.Max(0, (rect.Height - label.Height) / 2)));
                if (key is not null)
                {
                    var keyW = key.Width + 10;
                    var keyRect = new Rect(tx + label.Width + 6, rect.Top + (rect.Height - 17) / 2, keyW, 17);
                    var keyBg = active
                        ? new SolidColorBrush(Color.FromArgb(26, 15, 23, 42))
                        : new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
                    ctx.FillRectangle(keyBg, keyRect, 4f);
                    ctx.DrawText(key, new Point(keyRect.Left + 5, keyRect.Top + Math.Max(0, (keyRect.Height - key.Height) / 2)));
                }
            }

            regionPillRect = new Rect(x, segY, regionW, segH);
            DrawSegment(regionPillRect, !WindowOnlyMode, ModePillAction.Region, regionLabel, null);
            x += regionW + segGap;

            windowPillRect = new Rect(x, segY, windowW, segH);
            DrawSegment(windowPillRect, WindowOnlyMode, ModePillAction.Window, windowLabel, windowKey);
            x += windowW;

            if (hasRefreeze && refreezeLabel is not null && refreezeKey is not null)
            {
                var divX = x + 6;
                ctx.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)), 1), new Point(divX, segY + 5), new Point(divX, segY + segH - 5));
                x += 13;
                refreezePillRect = new Rect(x, segY, refreezeW, segH);
                DrawSegment(refreezePillRect, false, ModePillAction.Refreeze, refreezeLabel, refreezeKey);
            }
            else
            {
                refreezePillRect = default;
            }
        }
    }
}
