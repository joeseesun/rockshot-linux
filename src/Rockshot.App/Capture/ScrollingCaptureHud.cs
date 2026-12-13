/**
 * [INPUT]: 依赖 Avalonia、SkiaSharp、Infrastructure/L10n、Theme/Palette & UiKit、Rockshot.Core.Capture（ScrollCaptureAction、ScrollCaptureRules）
 * [OUTPUT]: ScrollingCaptureHud（高对比度深色胶囊滚动长截图 HUD：实时高度读数、分组 [Auto Scroll] | [Cancel] [Finish & Annotate] [Done] 与快捷键）
 * [POS]: 滚动长截图进行时的轻量悬浮控制条，不重叠选区内部安全滚动目标、零悬停抖动、自定义 StyledTip。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Capture;
using SkiaSharp;

namespace Rockshot.App.Capture;

internal sealed class ScrollingCaptureHud : Window
{
    private static readonly SolidColorBrush CapsuleBg = new(Color.Parse("#EB0F172A"));
    private static readonly SolidColorBrush CapsuleStroke = new(Color.Parse("#33FFFFFF"));
    private static readonly SolidColorBrush ButtonBg = new(Color.Parse("#1FFFFFFF"));
    private static readonly SolidColorBrush ButtonStroke = new(Color.Parse("#2BFFFFFF"));
    private static readonly SolidColorBrush DividerBrush = new(Color.Parse("#2EFFFFFF"));
    private static readonly SolidColorBrush TextLight = new(Color.Parse("#F8FAFC"));
    private static readonly SolidColorBrush TextMutedLight = new(Color.Parse("#CBD5E1"));
    private static readonly SolidColorBrush LiveDotBrush = new(Color.Parse("#4ADE80"));
    private static readonly SolidColorBrush AutoDotBrush = new(Color.Parse("#60A5FA"));

    private readonly Ellipse statusDot;
    private readonly TextBlock readoutLabel;
    private readonly Button autoScrollBtn;
    private readonly TextBlock autoScrollLabel;
    private bool autoScrolling;

    public event Action? AutoScrollToggleRequested;
    public event Action<ScrollCaptureAction>? Completed;

    public ScrollingCaptureHud(int initialWidth, int initialHeight)
    {
        Title = "Rockshot Scrolling Capture";
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;

        statusDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = LiveDotBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };

        readoutLabel = new TextBlock
        {
            Text = ScrollCaptureRules.FormatHeightReadout(initialWidth, initialHeight),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = TextLight,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 104,
        };

        var readoutGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 6, 0),
            Cursor = new Cursor(StandardCursorType.SizeAll),
            Children = { statusDot, readoutLabel },
        };
        readoutGroup.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(readoutGroup).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };

        autoScrollLabel = new TextBlock
        {
            Text = L10n.T("scroll.autoScroll"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = TextLight,
            VerticalAlignment = VerticalAlignment.Center,
        };
        autoScrollBtn = MakeCapsuleButton(autoScrollLabel, () => AutoScrollToggleRequested?.Invoke(), accent: false);
        ToolTip.SetTip(autoScrollBtn, UiKit.StyledTip(L10n.T("scroll.hudTip")));

        var divider = new Border
        {
            Width = 1,
            Height = 18,
            Background = DividerBrush,
            Margin = new Thickness(4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var cancelBtn = MakeCapsuleButton(
            new TextBlock { Text = L10n.T("scroll.cancel"), FontSize = 12, Foreground = TextMutedLight, VerticalAlignment = VerticalAlignment.Center },
            () => Completed?.Invoke(ScrollCaptureAction.Cancel),
            accent: false);
        ToolTip.SetTip(cancelBtn, UiKit.StyledTip("Esc"));

        var finishAnnotateBtn = MakeCapsuleButton(
            new TextBlock { Text = L10n.T("scroll.finishAnnotate"), FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = TextLight, VerticalAlignment = VerticalAlignment.Center },
            () => Completed?.Invoke(ScrollCaptureAction.FinishAndAnnotate),
            accent: false);

        var doneBtn = MakeCapsuleButton(
            new TextBlock { Text = L10n.T("scroll.done"), FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.BOnAccent, VerticalAlignment = VerticalAlignment.Center },
            () => Completed?.Invoke(ScrollCaptureAction.Done),
            accent: true);
        ToolTip.SetTip(doneBtn, UiKit.StyledTip("Enter"));

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                readoutGroup,
                autoScrollBtn,
                divider,
                cancelBtn,
                finishAnnotateBtn,
                doneBtn,
            },
        };

        Content = new Border
        {
            Background = CapsuleBg,
            BorderBrush = CapsuleStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(12, 7),
            Child = bar,
        };

        KeyDown += OnHudKeyDown;
    }

    public void UpdateReadout(int width, int height)
    {
        readoutLabel.Text = ScrollCaptureRules.FormatHeightReadout(width, height);
    }

    public void SetAutoScrolling(bool active)
    {
        autoScrolling = active;
        statusDot.Fill = active ? AutoDotBrush : LiveDotBrush;
        autoScrollLabel.Text = L10n.T(active ? "scroll.autoScrolling" : "scroll.autoScroll");
        autoScrollBtn.Background = active ? Palette.BAccent : ButtonBg;
        autoScrollBtn.BorderBrush = active ? Palette.BAccent : ButtonStroke;
    }

    public void PositionNear(SKRectI region)
    {
        var scale = RenderScaling > 0 ? RenderScaling : 1.0;
        var hudW = (int)Math.Round((Bounds.Width > 0 ? Bounds.Width : 540) * scale);
        var hudH = (int)Math.Round((Bounds.Height > 0 ? Bounds.Height : 44) * scale);
        var center = new PixelPoint(region.Left + region.Width / 2, region.Top + region.Height / 2);
        var work = Screens?.ScreenFromPoint(center)?.WorkingArea
                   ?? Screens?.Primary?.WorkingArea
                   ?? new Avalonia.PixelRect(0, 0, 1920, 1080);

        var (x, y) = ScrollCaptureRules.ComputeHudPosition(
            region.Left, region.Top, region.Width, region.Height,
            hudW, hudH,
            work.X, work.Y, work.Width, work.Height);
        Position = new PixelPoint(x, y);
    }

    public (int X, int Y, int Width, int Height) GetPhysicalBounds()
    {
        var scale = RenderScaling > 0 ? RenderScaling : 1.0;
        var w = (int)Math.Round((Bounds.Width > 0 ? Bounds.Width : 540) * scale);
        var h = (int)Math.Round((Bounds.Height > 0 ? Bounds.Height : 44) * scale);
        return (Position.X, Position.Y, w, h);
    }

    private void OnHudKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Completed?.Invoke(ScrollCaptureAction.Cancel);
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Return)
        {
            Completed?.Invoke(ScrollCaptureAction.Done);
            e.Handled = true;
        }
        else if (e.Key == Key.Space)
        {
            AutoScrollToggleRequested?.Invoke();
            e.Handled = true;
        }
    }

    private static Button MakeCapsuleButton(Control content, Action onClick, bool accent)
    {
        var btn = new Button
        {
            Content = content,
            Height = 28,
            Padding = new Thickness(10, 0),
            CornerRadius = new CornerRadius(14),
            Background = accent ? Palette.BAccent : ButtonBg,
            BorderBrush = accent ? Palette.BAccent : ButtonStroke,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
