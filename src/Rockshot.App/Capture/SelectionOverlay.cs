/**
 * [INPUT]: 依赖 SkiaSharp、Avalonia、Rockshot.Core.Capture.SelectionOverlayMath、Rockshot.Linux.WindowRectInfo
 * [OUTPUT]: SelectionResult、SelectionOverlay（冻结全屏选区窗口：双对比十字引导线、8x 放大镜、窗口吸附、C/X/Space/T 快捷键）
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

internal sealed record SelectionResult(SKRectI Rect, bool PinImmediately = false);

internal sealed class SelectionOverlay : Window
{
    private readonly SKBitmap frozen;
    private readonly Bitmap frozenAvalonia;
    private readonly IReadOnlyList<WindowRectInfo> windows;
    private readonly bool showMagnifier;
    private readonly bool colorPickerOnly;
    private readonly Action<string> onCopyColor;
    private readonly IReadOnlyList<CaptureShortcutTip> shortcutTips;
    private readonly TaskCompletionSource<SelectionResult?> tcs = new();
    private readonly OverlayCanvas canvas;

    public SelectionOverlay(
        SKBitmap frozen,
        IReadOnlyList<WindowRectInfo> windows,
        bool showMagnifier,
        bool colorPickerOnly,
        Action<string> onCopyColor,
        IReadOnlyList<CaptureShortcutTip>? shortcutTips = null)
    {
        this.frozen = frozen;
        this.frozenAvalonia = SkiaAvaloniaBridge.ToAvaloniaBitmap(frozen);
        this.windows = windows;
        this.showMagnifier = showMagnifier;
        this.colorPickerOnly = colorPickerOnly;
        this.onCopyColor = onCopyColor;
        this.shortcutTips = shortcutTips ?? [];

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
        };
    }

    public Task<SelectionResult?> RunSelectionAsync()
    {
        Show();
        Activate();
        return tcs.Task;
    }

    public void CompleteForTest(SKRectI rect)
    {
        tcs.TrySetResult(new SelectionResult(rect));
        Close();
    }

    private void OnOverlayKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                tcs.TrySetResult(null);
                Close();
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
                canvas.SpaceMoving = true;
                e.Handled = true;
                break;
            case Key.T when canvas.HasSelection:
                CommitSelection(pin: true);
                e.Handled = true;
                break;
            case Key.Enter when canvas.HasSelection:
                CommitSelection(pin: false);
                e.Handled = true;
                break;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space) canvas.SpaceMoving = false;
    }

    private void CommitSelection(bool pin)
    {
        var r = canvas.SelectionInBitmapPixels();
        if (r.Width < 2 || r.Height < 2) return;
        tcs.TrySetResult(new SelectionResult(r, pin));
        Close();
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

        public bool UseRgbFormat { get; set; }
        public bool SpaceMoving { get; set; }
        public bool HasSelection => Math.Abs(dragEnd.X - dragStart.X) > 3 && Math.Abs(dragEnd.Y - dragStart.Y) > 3;

        public OverlayCanvas(SelectionOverlay owner)
        {
            this.owner = owner;
            ClipToBounds = true;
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
            if (owner.colorPickerOnly)
            {
                owner.onCopyColor(CurrentColorText());
                owner.tcs.TrySetResult(null);
                owner.Close();
                return;
            }
            dragging = true;
            dragStart = pt;
            dragEnd = pt;
            lastDragPos = pt;
            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            dragEnd = e.GetPosition(this);
            if (!HasSelection && hoveredWindow is { Width: > 10, Height: > 10 } hw)
            {
                dragStart = hw.TopLeft;
                dragEnd = hw.BottomRight;
            }
            if (HasSelection) owner.CommitSelection(pin: false);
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

                // 双对比选区框
                ctx.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), 2.4), r);
                ctx.DrawRectangle(new Pen(Brushes.White, 1.2), r);

                var pxRect = SelectionInBitmapPixels();
                DrawPill(ctx, $"{pxRect.Width} × {pxRect.Height}", new Point(r.Left, Math.Max(8, r.Top - 28)));
            }
            else
            {
                ctx.FillRectangle(dim, full);
                DrawOpticalGuides(ctx, full, cursorPos);
            }

            if (owner.showMagnifier)
                DrawMagnifier(ctx, full, cursorPos);

            if (!dragging && owner.shortcutTips.Count > 0)
                DrawShortcutTipsPill(ctx, full, owner.shortcutTips);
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

        private static void DrawShortcutTipsPill(DrawingContext ctx, Rect full, IReadOnlyList<CaptureShortcutTip> tips)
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
        }
    }
}
