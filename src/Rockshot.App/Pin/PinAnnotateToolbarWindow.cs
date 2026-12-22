/**
 * [INPUT]: 依赖 Avalonia、SkiaSharp、Annotate/AnnotateDocument、Rockshot.Core.Pin.PinAnnotateToolbarLayout、Theme/Palette & UiKit、Infrastructure/L10n
 * [OUTPUT]: PinAnnotateToolbarWindow（Linux 钉图外挂悬浮标注工具条：12 个高频矢量工具、撤销/重做、完整编辑器/复制/取消/完成 + 颜色/线宽/文字/箭头/打码上下文属性行）
 * [POS]: 钉图原地标注的外部浮动工具栏窗口，随 PinWindow 自动停靠在下方（贴底自动翻上）并夹紧在屏幕可见区内。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Rockshot.App.Annotate;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Pin;
using SkiaSharp;

namespace Rockshot.App.Pin;

internal sealed class PinAnnotateToolbarWindow : Window
{
    private static readonly (AnnotateTool Tool, string Path, string Key, string Shortcut)[] Tools =
    [
        (AnnotateTool.Select, "M6 4l0 14 4-4 4 6 2-1-4-6 5 0z", "annotate.tool.select", "V"),
        (AnnotateTool.Rectangle, "M4 6h16v12H4z", "annotate.tool.rectangle", "R"),
        (AnnotateTool.FilledRectangle, "M4 6h16v12H4z M4 10h16 M4 14h16", "annotate.tool.filled", "F"),
        (AnnotateTool.Ellipse, "M12 5a8 7 0 1 0 0 14 8 7 0 1 0 0-14z", "annotate.tool.ellipse", "O"),
        (AnnotateTool.Arrow, "M5 19L18 6 M10 5h9v9", "annotate.tool.arrow", "A"),
        (AnnotateTool.Line, "M5 19L19 5", "annotate.tool.line", "L"),
        (AnnotateTool.Text, "M5 5h14 M12 5v14", "annotate.tool.text", "T"),
        (AnnotateTool.Pen, Icons.PenLine, "annotate.tool.pen", "P"),
        (AnnotateTool.Highlighter, "M3 21h18 M7 16L15 4l4 3-8 12z", "annotate.tool.highlighter", "H"),
        (AnnotateTool.Blur, Icons.Grid, "annotate.tool.blur", "B"),
        (AnnotateTool.Spotlight, "M12 4a8 8 0 1 0 0 16 8 8 0 1 0 0-16z M12 9a3 3 0 1 0 0 6 3 3 0 1 0 0-6z", "annotate.tool.spotlight", "S"),
        (AnnotateTool.Counter, "M12 4a8 8 0 1 0 0 16 8 8 0 1 0 0-16z M12 8v8", "annotate.tool.counter", "N"),
    ];

    private static readonly SKColor[] Swatches =
    [
        new(0xEF, 0x44, 0x44), new(0xF9, 0x73, 0x16), new(0xEA, 0xB3, 0x08),
        new(0x22, 0xC5, 0x5E), new(0x3B, 0x82, 0xF6), new(0xA8, 0x55, 0xF7),
        new(0x0F, 0x17, 0x2A), new(0xFF, 0xFF, 0xFF),
    ];

    private static readonly float[] StrokeWidths = [2f, 4f, 6f, 8f];

    private static readonly (string Id, string Label)[] FontOptions =
    [
        ("lxgw", "霞鹜文楷"),
        ("serif", "思源宋体"),
        ("sans", "思源黑体"),
        ("smiley", "得意黑"),
        ("mono", "JetBrains Mono"),
    ];

    private readonly StackPanel stack = new() { Spacing = 6 };
    private readonly Border mainBar;
    private readonly Border propsBar;
    private readonly StackPanel toolRow = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly StackPanel propsRow = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel contextRow = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

    private readonly Func<AnnotateTool> getTool;
    private readonly Func<SKColor> getColor;
    private readonly Func<float> getStroke;
    private readonly Func<ArrowCurve> getCurve;
    private readonly Func<StrokePattern> getPattern;
    private readonly Func<RedactStyle> getRedact;
    private readonly Func<string> getFontId;
    private readonly Func<float> getFontSize;
    private readonly Func<bool> getTextBold;
    private readonly Func<bool> getTextPill;
    private readonly Func<bool> canUndo;
    private readonly Func<bool> canRedo;

    private readonly Action<AnnotateTool> onSelectTool;
    private readonly Action<SKColor> onSelectColor;
    private readonly Action<float> onSelectStroke;
    private readonly Action<ArrowCurve> onSelectCurve;
    private readonly Action<StrokePattern> onSelectPattern;
    private readonly Action<RedactStyle> onSelectRedact;
    private readonly Action<string> onSelectFont;
    private readonly Action<float> onSelectFontSize;
    private readonly Action onToggleBold;
    private readonly Action onTogglePill;
    private readonly Action onUndo;
    private readonly Action onRedo;
    private readonly Action onOpenEditor;
    private readonly Action onCopy;
    private readonly Action onCancel;
    private readonly Action onCommit;

    private bool placedAbove;

    public PinAnnotateToolbarWindow(
        Func<AnnotateTool> getTool,
        Func<SKColor> getColor,
        Func<float> getStroke,
        Func<ArrowCurve> getCurve,
        Func<StrokePattern> getPattern,
        Func<RedactStyle> getRedact,
        Func<string> getFontId,
        Func<float> getFontSize,
        Func<bool> getTextBold,
        Func<bool> getTextPill,
        Func<bool> canUndo,
        Func<bool> canRedo,
        Action<AnnotateTool> onSelectTool,
        Action<SKColor> onSelectColor,
        Action<float> onSelectStroke,
        Action<ArrowCurve> onSelectCurve,
        Action<StrokePattern> onSelectPattern,
        Action<RedactStyle> onSelectRedact,
        Action<string> onSelectFont,
        Action<float> onSelectFontSize,
        Action onToggleBold,
        Action onTogglePill,
        Action onUndo,
        Action onRedo,
        Action onOpenEditor,
        Action onCopy,
        Action onCancel,
        Action onCommit)
    {
        this.getTool = getTool;
        this.getColor = getColor;
        this.getStroke = getStroke;
        this.getCurve = getCurve;
        this.getPattern = getPattern;
        this.getRedact = getRedact;
        this.getFontId = getFontId;
        this.getFontSize = getFontSize;
        this.getTextBold = getTextBold;
        this.getTextPill = getTextPill;
        this.canUndo = canUndo;
        this.canRedo = canRedo;

        this.onSelectTool = onSelectTool;
        this.onSelectColor = onSelectColor;
        this.onSelectStroke = onSelectStroke;
        this.onSelectCurve = onSelectCurve;
        this.onSelectPattern = onSelectPattern;
        this.onSelectRedact = onSelectRedact;
        this.onSelectFont = onSelectFont;
        this.onSelectFontSize = onSelectFontSize;
        this.onToggleBold = onToggleBold;
        this.onTogglePill = onTogglePill;
        this.onUndo = onUndo;
        this.onRedo = onRedo;
        this.onOpenEditor = onOpenEditor;
        this.onCopy = onCopy;
        this.onCancel = onCancel;
        this.onCommit = onCommit;

        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        mainBar = new Border
        {
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(8, 4, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = toolRow,
        };

        var propsStack = new StackPanel { Spacing = 4 };
        propsStack.Children.Add(propsRow);
        propsStack.Children.Add(contextRow);

        propsBar = new Border
        {
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(8, 4, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = propsStack,
        };

        Content = stack;
        RebuildStackOrder();
        Sync();
    }

    public void Reposition(Window owner)
    {
        try
        {
            var screen = Screens.ScreenFromWindow(owner) ?? Screens.Primary;
            if (screen is null) return;
            var area = screen.WorkingArea;
            var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
            var pinFrame = new PinRect(owner.Position.X / scale, owner.Position.Y / scale, owner.Bounds.Width, owner.Bounds.Height);
            var work = new PinRect(area.X / scale, area.Y / scale, area.Width / scale, area.Height / scale);
            var w = Bounds.Width > 1 ? Bounds.Width : 520;
            var h = Bounds.Height > 1 ? Bounds.Height : 88;
            var placed = PinAnnotateToolbarLayout.Place(pinFrame, w, h, work);
            if (placedAbove != placed.PlacedAbove)
            {
                placedAbove = placed.PlacedAbove;
                RebuildStackOrder();
            }
            Position = new PixelPoint((int)Math.Round(placed.Frame.X * scale), (int)Math.Round(placed.Frame.Y * scale));
        }
        catch
        {
            // Headless / Wayland 合成器禁止窗口绝对定位时安全跳过
        }
    }

    public void Sync()
    {
        var tool = getTool();
        toolRow.Children.Clear();
        foreach (var (t, path, key, shortcut) in Tools)
        {
            var btn = UiKit.IconButton(path, $"{L10n.T(key)} ({shortcut})", () =>
            {
                onSelectTool(t);
                Sync();
            }, size: 28, active: tool == t);
            toolRow.Children.Add(btn);
        }

        toolRow.Children.Add(Divider());
        var undoBtn = UiKit.IconButton(Icons.Undo, $"{L10n.T("annotate.undo")} (Ctrl+Z)", () => { onUndo(); Sync(); }, size: 28);
        undoBtn.IsEnabled = canUndo();
        var redoBtn = UiKit.IconButton(Icons.Redo, $"{L10n.T("annotate.redo")} (Ctrl+Shift+Z)", () => { onRedo(); Sync(); }, size: 28);
        redoBtn.IsEnabled = canRedo();
        toolRow.Children.Add(undoBtn);
        toolRow.Children.Add(redoBtn);

        toolRow.Children.Add(Divider());
        toolRow.Children.Add(UiKit.IconButton(Icons.Code, L10n.T("pin.annotate.openEditor"), onOpenEditor, size: 28));
        toolRow.Children.Add(UiKit.IconButton(Icons.Copy, $"{L10n.T("annotate.copy")} (Ctrl+C)", onCopy, size: 28));
        toolRow.Children.Add(UiKit.IconButton(Icons.Close, L10n.T("pin.annotate.cancel"), onCancel, size: 28));
        toolRow.Children.Add(UiKit.ActionButton("✓", onCommit, primary: true, height: 28));

        propsRow.Children.Clear();
        var activeColor = getColor();
        foreach (var swatch in Swatches)
        {
            var selected = swatch == activeColor;
            var btn = new Button
            {
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(swatch.Alpha, swatch.Red, swatch.Green, swatch.Blue)),
                BorderBrush = selected ? Brushes.White : Palette.BStroke,
                BorderThickness = new Thickness(selected ? 2 : 1),
            };
            btn.Click += (_, _) => { onSelectColor(swatch); Sync(); };
            propsRow.Children.Add(btn);
        }

        propsRow.Children.Add(Divider());
        var activeStroke = getStroke();
        foreach (var width in StrokeWidths)
        {
            var active = Math.Abs(activeStroke - width) < 0.5f;
            var btn = new Button
            {
                Content = $"{width:0}",
                Height = 24,
                MinWidth = 24,
                Padding = new Thickness(4, 0, 4, 0),
                FontSize = 11,
                Background = active ? Palette.BAccent : Brushes.Transparent,
                Foreground = active ? Brushes.White : Palette.BText,
                CornerRadius = new CornerRadius(6),
            };
            btn.Click += (_, _) => { onSelectStroke(width); Sync(); };
            propsRow.Children.Add(btn);
        }

        contextRow.Children.Clear();
        if (tool == AnnotateTool.Text)
        {
            var fontId = getFontId();
            var fontCombo = new ComboBox
            {
                Height = 24,
                FontSize = 11,
                ItemsSource = FontOptions.Select(f => f.Label).ToList(),
                SelectedIndex = Math.Max(0, Array.FindIndex(FontOptions, f => f.Id == fontId)),
            };
            fontCombo.SelectionChanged += (_, _) =>
            {
                if (fontCombo.SelectedIndex >= 0 && fontCombo.SelectedIndex < FontOptions.Length)
                    onSelectFont(FontOptions[fontCombo.SelectedIndex].Id);
            };
            contextRow.Children.Add(fontCombo);

            var size = getFontSize();
            var minus = MiniChip("−", false, () => { onSelectFontSize(Math.Max(10f, size - 2f)); Sync(); });
            var readout = new TextBlock
            {
                Text = $"{size:0}",
                FontSize = 11,
                Foreground = Palette.BText,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 2, 0),
            };
            var plus = MiniChip("+", false, () => { onSelectFontSize(Math.Min(120f, size + 2f)); Sync(); });
            contextRow.Children.Add(minus);
            contextRow.Children.Add(readout);
            contextRow.Children.Add(plus);
            contextRow.Children.Add(MiniChip("B", getTextBold(), () => { onToggleBold(); Sync(); }));
            contextRow.Children.Add(MiniChip("BG", getTextPill(), () => { onTogglePill(); Sync(); }));
        }
        else if (tool == AnnotateTool.Arrow)
        {
            var curve = getCurve();
            contextRow.Children.Add(MiniChip("↗", curve == ArrowCurve.Straight, () => { onSelectCurve(ArrowCurve.Straight); Sync(); }));
            contextRow.Children.Add(MiniChip("↰", curve == ArrowCurve.Left, () => { onSelectCurve(ArrowCurve.Left); Sync(); }));
            contextRow.Children.Add(MiniChip("↱", curve == ArrowCurve.Right, () => { onSelectCurve(ArrowCurve.Right); Sync(); }));
        }
        else if (tool is AnnotateTool.Rectangle or AnnotateTool.Ellipse or AnnotateTool.Line)
        {
            var pattern = getPattern();
            contextRow.Children.Add(MiniChip("—", pattern == StrokePattern.Solid, () => { onSelectPattern(StrokePattern.Solid); Sync(); }));
            contextRow.Children.Add(MiniChip("--", pattern == StrokePattern.Dashed, () => { onSelectPattern(StrokePattern.Dashed); Sync(); }));
            contextRow.Children.Add(MiniChip("··", pattern == StrokePattern.Dotted, () => { onSelectPattern(StrokePattern.Dotted); Sync(); }));
        }
        else if (tool == AnnotateTool.Blur)
        {
            var redact = getRedact();
            contextRow.Children.Add(MiniChip("▦", redact == RedactStyle.Mosaic, () => { onSelectRedact(RedactStyle.Mosaic); Sync(); }));
            contextRow.Children.Add(MiniChip("◌", redact == RedactStyle.Blur, () => { onSelectRedact(RedactStyle.Blur); Sync(); }));
            contextRow.Children.Add(MiniChip("▤", redact == RedactStyle.Skeleton, () => { onSelectRedact(RedactStyle.Skeleton); Sync(); }));
            contextRow.Children.Add(MiniChip("■", redact == RedactStyle.Solid, () => { onSelectRedact(RedactStyle.Solid); Sync(); }));
        }
        contextRow.IsVisible = contextRow.Children.Count > 0;
    }

    private void RebuildStackOrder()
    {
        stack.Children.Clear();
        if (placedAbove)
        {
            stack.Children.Add(propsBar);
            stack.Children.Add(mainBar);
        }
        else
        {
            stack.Children.Add(mainBar);
            stack.Children.Add(propsBar);
        }
    }

    private static Button MiniChip(string label, bool active, Action onClick)
    {
        var btn = new Button
        {
            Content = label,
            Height = 22,
            MinWidth = 24,
            Padding = new Thickness(5, 0, 5, 0),
            FontSize = 11,
            Background = active ? Palette.BAccent : Palette.BSidebarBg,
            Foreground = active ? Brushes.White : Palette.BText,
            CornerRadius = new CornerRadius(5),
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Border Divider() => new()
    {
        Width = 1,
        Height = 18,
        Margin = new Thickness(4, 0, 4, 0),
        Background = Palette.BStroke,
        VerticalAlignment = VerticalAlignment.Center,
    };
}
