/**
 * [INPUT]: 依赖 Avalonia、SkiaSharp、Infrastructure/L10n & SkiaAvaloniaBridge、Theme/Palette & UiKit、Rockshot.Core.Ocr.ComparisonWindowLayout
 * [OUTPUT]: ComparisonImagePane（OCR 结果窗与截图翻译窗共用的可缩放原图对照栏）
 * [POS]: 左侧原图对照面板，支持滚轮与按钮缩放（50%–400%）、双击还原与像素尺寸展示，零悬停抖动、自定义 StyledTip。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Ocr;
using SkiaSharp;

namespace Rockshot.App.Ocr;

internal sealed class ComparisonImagePane : Border, IDisposable
{
    private readonly Image imageView;
    private readonly ScrollViewer scroller;
    private readonly TextBlock sizeLabel;
    private readonly TextBlock zoomLabel;

    private Bitmap? currentAvaloniaBitmap;
    private int imagePixelWidth;
    private int imagePixelHeight;
    private double zoom = 1.0;

    public bool HasImage => currentAvaloniaBitmap is not null;

    public ComparisonImagePane()
    {
        Background = Palette.BSidebarBg;
        BorderBrush = Palette.BStroke;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(9);
        Padding = new Thickness(10, 8, 10, 10);

        sizeLabel = new TextBlock
        {
            FontSize = 11,
            Foreground = Palette.BTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };

        zoomLabel = new TextBlock
        {
            Text = "100%",
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.BText,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MinWidth = 40,
            TextAlignment = TextAlignment.Center,
        };

        var zoomOutBtn = UiKit.IconButton(Icons.ZoomOut, L10n.T("annotate.zoomOut"), () => SetZoom(ComparisonWindowLayout.StepZoom(zoom, zoomIn: false)), size: 24);
        zoomOutBtn.Cursor = new Cursor(StandardCursorType.Hand);

        var resetBtn = new Button
        {
            Content = zoomLabel,
            Height = 24,
            Padding = new Thickness(4, 0),
            CornerRadius = new CornerRadius(6),
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(resetBtn, UiKit.StyledTip(L10n.T("ocr.zoomReset")));
        resetBtn.Click += (_, _) => ResetZoom();

        var zoomInBtn = UiKit.IconButton(Icons.ZoomIn, L10n.T("annotate.zoomIn"), () => SetZoom(ComparisonWindowLayout.StepZoom(zoom, zoomIn: true)), size: 24);
        zoomInBtn.Cursor = new Cursor(StandardCursorType.Hand);

        var zoomControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { zoomOutBtn, resetBtn, zoomInBtn },
        };

        var titleStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = L10n.T("ocr.imagePaneTitle"),
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Palette.BText,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                sizeLabel,
            },
        };

        var header = new DockPanel
        {
            Margin = new Thickness(0, 0, 0, 8),
        };
        DockPanel.SetDock(zoomControls, Dock.Right);
        header.Children.Add(zoomControls);
        header.Children.Add(titleStack);

        imageView = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        imageView.DoubleTapped += (_, _) => ResetZoom();

        scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border
            {
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(4),
                Child = imageView,
            },
        };
        scroller.PointerWheelChanged += OnScrollerWheelChanged;
        scroller.SizeChanged += (_, _) => ApplyZoomGeometry();

        var imageFrame = new Border
        {
            Background = Palette.BWindowBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            ClipToBounds = true,
            Child = scroller,
        };

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(imageFrame);
        Child = root;
    }

    public void SetImage(SKBitmap? bitmap)
    {
        var previous = currentAvaloniaBitmap;
        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            currentAvaloniaBitmap = null;
            imagePixelWidth = 0;
            imagePixelHeight = 0;
            imageView.Source = null;
            sizeLabel.Text = "";
        }
        else
        {
            imagePixelWidth = bitmap.Width;
            imagePixelHeight = bitmap.Height;
            currentAvaloniaBitmap = SkiaAvaloniaBridge.ToAvaloniaBitmap(bitmap);
            imageView.Source = currentAvaloniaBitmap;
            sizeLabel.Text = $"{imagePixelWidth} × {imagePixelHeight}";
        }
        previous?.Dispose();
        zoom = 1.0;
        ApplyZoomGeometry();
    }

    public void ResetZoom() => SetZoom(1.0);

    private void SetZoom(double next)
    {
        zoom = ComparisonWindowLayout.ClampZoom(next);
        ApplyZoomGeometry();
    }

    private void ApplyZoomGeometry()
    {
        zoomLabel.Text = $"{Math.Round(zoom * 100)}%";
        if (currentAvaloniaBitmap is null || imagePixelWidth <= 0 || imagePixelHeight <= 0)
        {
            imageView.Width = double.NaN;
            imageView.Height = double.NaN;
            return;
        }

        if (Math.Abs(zoom - 1.0) < 0.01)
        {
            var availW = Math.Max(180, scroller.Bounds.Width - 16);
            var availH = Math.Max(160, scroller.Bounds.Height - 16);
            var fitScale = Math.Min(1.0, Math.Min(availW / imagePixelWidth, availH / imagePixelHeight));
            imageView.Width = Math.Max(40, Math.Round(imagePixelWidth * fitScale));
            imageView.Height = Math.Max(40, Math.Round(imagePixelHeight * fitScale));
            return;
        }

        var baseW = Math.Max(180, scroller.Bounds.Width - 16);
        var baseH = Math.Max(160, scroller.Bounds.Height - 16);
        var baseFit = Math.Min(1.0, Math.Min(baseW / imagePixelWidth, baseH / imagePixelHeight));
        imageView.Width = Math.Max(40, Math.Round(imagePixelWidth * baseFit * zoom));
        imageView.Height = Math.Max(40, Math.Round(imagePixelHeight * baseFit * zoom));
    }

    private void OnScrollerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) && Math.Abs(zoom - 1.0) >= 0.01)
            return;

        if (Math.Abs(e.Delta.Y) < 0.01) return;
        SetZoom(ComparisonWindowLayout.StepZoom(zoom, zoomIn: e.Delta.Y > 0));
        e.Handled = true;
    }

    public void Dispose()
    {
        imageView.Source = null;
        currentAvaloniaBitmap?.Dispose();
        currentAvaloniaBitmap = null;
    }
}
