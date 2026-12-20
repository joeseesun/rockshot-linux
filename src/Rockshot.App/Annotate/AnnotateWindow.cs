/**
 * [INPUT]: 依赖 Avalonia、SkiaSharp、Annotate/AnnotateDocument & AnnotateRenderer & MockupWindow、Rockshot.Core（Privacy/Annotate/Media/Capture）、Rockshot.Linux（OcrEngine/ImageCodec/ClipboardBackend）
 * [OUTPUT]: AnnotateWindow（全功能标注编辑器：自适应紧凑窗体、可折叠侧边属性栏与非白色纯色记忆、全套工具与单字母快捷键、富文字与开源中文字体、原位改字、自动敏感信息打码、图像调整、背景美化、旋转翻转、复制/保存/云分享/Mockup）
 * [POS]: 标注编辑主窗口。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Annotate;
using Rockshot.Core.Config;
using Rockshot.Core.Media;
using Rockshot.Core.Privacy;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Annotate;

internal sealed partial class AnnotateWindow : Window
{
    public static Action<string>? Saved { get; set; }
    public static Func<string>? DefaultDirectory { get; set; }
    public static Func<string>? WatermarkText { get; set; }
    public static Action<string>? WatermarkTextUsed { get; set; }
    public static Action<SKBitmap>? CopyBitmap { get; set; }
    public static Action<string>? ShareFile { get; set; }
    public static ClipLibrary? Library { get; set; }
    public static Func<string>? LastSolidColor { get; set; }
    public static Action<string>? LastSolidColorUsed { get; set; }
    public static Func<bool>? ShowSidebarOnOpen { get; set; }
    public static Action<bool>? ShowSidebarOnOpenChanged { get; set; }
    public static Func<bool>? ScrollWheelAdjustEnabled { get; set; }
    public static Func<RockshotConfig.AnnotateSection>? ToolDefaults { get; set; }
    public static Action<RockshotConfig.AnnotateSection>? ToolDefaultsChanged { get; set; }

    private static readonly SKColor[] Swatches =
    [
        new(0xEF, 0x44, 0x44), new(0xF9, 0x73, 0x16), new(0xEA, 0xB3, 0x08),
        new(0x22, 0xC5, 0x5E), new(0x3B, 0x82, 0xF6), new(0xA8, 0x55, 0xF7),
        new(0x0F, 0x17, 0x2A), new(0xFF, 0xFF, 0xFF),
    ];

    private readonly AnnotateDocument doc;
    private readonly Image previewImage;
    private readonly Border canvasFrame;
    private readonly TextBlock statusLabel;
    private readonly StackPanel rightInspector;
    private readonly Border inspectorPanel;
    private string? backingPath;

    private AnnotateTool activeTool = AnnotateTool.Rectangle;
    private SKColor activeColor = Swatches[0];
    private float activeStrokeWidth = 3.5f;
    private StrokePattern activePattern = StrokePattern.Solid;
    private ArrowCurve activeCurve = ArrowCurve.Straight;
    private RedactStyle activeRedact = RedactStyle.Mosaic;
    private string activeFontId = "lxgw";
    private string activeSticker = "zhHighlight";
    private float activeRectCornerRadius = 6f;
    private float activeFilledCornerRadius = 6f;
    private float activeSpotlightCornerRadius = 8f;
    private int activeBlurIntensity = 10;
    private float activeSpotlightOpacity = 0.57f;
    private float activeFontSize = 22f;
    private float activeMagnifierZoom = 2.5f;
    private float activeMagnifierStroke = 4f;
    private float activeCounterStroke = 3f;
    private float activeWatermarkOpacity = 0.22f;

    private bool dragging;
    private SKPoint dragStart;
    private AnnotationItem? liveItem;
    private AnnotationItem? selectedItem;
    private TextBoxHitZone activeTextHandle = TextBoxHitZone.None;
    private SKRect textResizeStartBounds;
    private float textResizeStartFontSize;
    private float? textResizeStartMaxWidth;
    private float? textResizeStartMinHeight;
    private bool textHandleMutated;
    private bool isModalOpen;
    private Button? copyButton;
    private TextBlock? copyButtonLabel;
    private DispatcherTimer? copyFlashTimer;

    public AnnotateDocument Document => doc;

    private void LoadPersistedToolDefaults()
    {
        if (ToolDefaults?.Invoke() is not { } d) return;
        activeStrokeWidth = (float)Math.Clamp(d.StrokeWidth, 1, 20);
        if (SKColor.TryParse(d.Color, out var c)) activeColor = c;
        if (Enum.TryParse<StrokePattern>(d.DashStyle, ignoreCase: true, out var pat)) activePattern = pat;
        activeRectCornerRadius = (float)Math.Clamp(d.CornerRadius, 0, 80);
        activeFilledCornerRadius = (float)Math.Clamp(d.CornerRadius, 0, 80);
        activeBlurIntensity = Math.Clamp(d.BlurIntensity, 1, 40);
        activeFontSize = (float)Math.Clamp(d.FontSize, 8, 144);
        activeRedact = d.BlurStyle.ToLowerInvariant() switch
        {
            "gaussian" or "blur" => RedactStyle.Blur,
            "skeleton" => RedactStyle.Skeleton,
            "solid" => RedactStyle.Solid,
            _ => RedactStyle.Mosaic,
        };
        activeCurve = d.ArrowPathStyle.ToLowerInvariant() switch
        {
            "curvedleft" or "left" => ArrowCurve.Left,
            "curvedright" or "right" => ArrowCurve.Right,
            _ => ArrowCurve.Straight,
        };
    }

    private void SavePersistedToolDefaults()
    {
        if (ToolDefaultsChanged is null) return;
        var section = ToolDefaults?.Invoke() ?? new RockshotConfig.AnnotateSection();
        section.StrokeWidth = Math.Clamp(activeStrokeWidth, 1, 20);
        section.Color = $"#{activeColor.Red:X2}{activeColor.Green:X2}{activeColor.Blue:X2}";
        section.DashStyle = activePattern.ToString().ToLowerInvariant();
        section.CornerRadius = Math.Clamp(activeRectCornerRadius, 0, 80);
        section.BlurIntensity = Math.Clamp(activeBlurIntensity, 1, 40);
        section.FontSize = Math.Clamp(activeFontSize, 8, 144);
        section.BlurStyle = activeRedact switch
        {
            RedactStyle.Blur => "gaussian",
            RedactStyle.Skeleton => "skeleton",
            RedactStyle.Solid => "solid",
            _ => "pixelated",
        };
        section.ArrowPathStyle = activeCurve switch
        {
            ArrowCurve.Left => "curvedLeft",
            ArrowCurve.Right => "curvedRight",
            _ => "straight",
        };
        ToolDefaultsChanged(section);
    }

    public AnnotateWindow(SKBitmap bitmap, string? filePath, AnnotateTool initialTool = AnnotateTool.Rectangle)
    {
        doc = new AnnotateDocument(bitmap)
        {
            Background = new BackgroundStyle(
                SolidHex: BackdropStudioMath.NormalizeRememberedBackdropHex(LastSolidColor?.Invoke(), "#1E293B")),
        };
        backingPath = filePath;
        activeTool = initialTool;
        LoadPersistedToolDefaults();

        Title = filePath is not null ? $"Rockshot — {Path.GetFileName(filePath)}" : "Rockshot Annotate";
        var (prefW, prefH) = BackdropStudioMath.PreferredEditorWindowSize(
            bitmap.Width,
            bitmap.Height,
            1440,
            900);
        Width = prefW;
        Height = prefH;
        MinWidth = 720;
        MinHeight = 480;
        Background = Palette.BWindowBg;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        previewImage = new Image { Stretch = Stretch.Uniform };
        canvasFrame = new Border
        {
            Background = Palette.BSidebarBg,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Child = previewImage,
        };
        canvasFrame.PointerPressed += OnCanvasPointerPressed;
        canvasFrame.PointerMoved += OnCanvasPointerMoved;
        canvasFrame.PointerReleased += OnCanvasPointerReleased;
        canvasFrame.PointerWheelChanged += OnCanvasPointerWheelChanged;

        statusLabel = new TextBlock { FontSize = 11.5, Foreground = Palette.BTextMuted, VerticalAlignment = VerticalAlignment.Center };
        rightInspector = new StackPanel { Spacing = 10, Width = 236 };

        var root = new DockPanel();
        var topBar = BuildTopToolbar();
        DockPanel.SetDock(topBar, Dock.Top);
        var bottomBar = new Border
        {
            Padding = new Thickness(14, 7),
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = statusLabel,
        };
        DockPanel.SetDock(bottomBar, Dock.Bottom);

        inspectorPanel = new Border
        {
            Width = 260,
            IsVisible = ShowSidebarOnOpen?.Invoke() ?? true,
            Background = Palette.BSidebarBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(12),
            Child = new ScrollViewer { Content = rightInspector },
        };
        DockPanel.SetDock(inspectorPanel, Dock.Right);

        root.Children.Add(topBar);
        root.Children.Add(bottomBar);
        root.Children.Add(inspectorPanel);
        var centerViewport = new Grid
        {
            Children =
            {
                new Border { Padding = new Thickness(14), Child = canvasFrame },
                BuildWheelHud(),
            },
        };
        root.Children.Add(centerViewport);
        Content = root;

        AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        Closed += (_, _) =>
        {
            FlushWheelTransaction();
            wheelHudTimer?.Stop();
            copyFlashTimer?.Stop();
            copyFlashTimer = null;
            SkiaAvaloniaBridge.ReplaceSource(previewImage, null);
        };
        RebuildInspector();
        RefreshCanvas();
    }

    public static AnnotateWindow Open(SKBitmap bitmap, string? filePath, AnnotateTool tool = AnnotateTool.Rectangle)
    {
        var w = new AnnotateWindow(bitmap, filePath, tool);
        w.Show();
        return w;
    }

    public static AnnotateWindow OpenFile(string path, AnnotateTool tool = AnnotateTool.Rectangle) =>
        Open(ImageCodec.Load(path), path, tool);

    public SKBitmap RenderExport() => AnnotateRenderer.Render(doc, includeBackground: true);

    public void RefreshForTest() => RefreshCanvas();

    public void MarkClean() => doc.Dirty = false;

    public void ApplyAdjustmentsForTest(ImageAdjustments adj)
    {
        doc.Commit(() => doc.Adjustments = adj);
        RefreshCanvas();
    }

    private Control BuildTopToolbar()
    {
        var tools = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        void AddTool(AnnotateTool tool, string label)
        {
            var btn = new Button
            {
                Content = new TextBlock { Text = label, FontSize = 11.5, Foreground = Palette.BText },
                Height = 28,
                Padding = new Thickness(8, 0),
                Margin = new Thickness(0, 0, 4, 4),
                CornerRadius = new CornerRadius(6),
                Background = Palette.BCardBg,
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
            };
            btn.Click += (_, _) => SelectTool(tool);
            tools.Children.Add(btn);
        }

        AddTool(AnnotateTool.Select, "V 选");
        AddTool(AnnotateTool.Rectangle, "R 框");
        AddTool(AnnotateTool.FilledRectangle, "F 实");
        AddTool(AnnotateTool.Ellipse, "O 圆");
        AddTool(AnnotateTool.Arrow, "A 箭");
        AddTool(AnnotateTool.Line, "L 线");
        AddTool(AnnotateTool.Pen, "P 笔");
        AddTool(AnnotateTool.Highlighter, "H 荧");
        AddTool(AnnotateTool.Text, "T 字");
        AddTool(AnnotateTool.Counter, "N 序");
        AddTool(AnnotateTool.Blur, "B 码");
        AddTool(AnnotateTool.Spotlight, "S 聚");
        AddTool(AnnotateTool.Crop, "C 裁");
        AddTool(AnnotateTool.Magnifier, "M 镜");
        AddTool(AnnotateTool.Measure, "U 尺");
        AddTool(AnnotateTool.Stamp, "印章");
        AddTool(AnnotateTool.InPlaceText, "改字");

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                UiKit.IconButton(Icons.Undo, "Undo (Ctrl+Z)", PerformUndo, size: 28),
                UiKit.IconButton(Icons.Redo, "Redo (Ctrl+Y)", PerformRedo, size: 28),
                UiKit.ActionButton("Sidebar", () =>
                {
                    inspectorPanel.IsVisible = !inspectorPanel.IsVisible;
                    ShowSidebarOnOpenChanged?.Invoke(inspectorPanel.IsVisible);
                }, height: 28),
                UiKit.ActionButton("Auto Redact", () => _ = AutoRedactSensitiveAsync(), height: 28),
                UiKit.ActionButton("Watermark", AddWatermark, height: 28),
                UiKit.ActionButton("3D Mockup", () => MockupWindow.Open(RenderExport()), height: 28),
                BuildCopyActionButton(),
                UiKit.ActionButton(L10n.T("qa.save"), () => _ = SaveAsync(), primary: true, iconPath: Icons.Save, height: 28),
                UiKit.IconButton(Icons.Cloud, "Cloud Share", ShareExport, size: 28),
            },
        };

        return new Border
        {
            Padding = new Thickness(12, 8),
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new DockPanel
            {
                Children =
                {
                    DockRight(actions),
                    tools,
                },
            },
        };
    }

    private Button BuildCopyActionButton()
    {
        copyButtonLabel = new TextBlock
        {
            Text = L10n.T("annotate.copy"),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12.5,
            Foreground = Palette.BText,
        };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Palette.Icon(Icons.Copy, 14, Palette.BText), copyButtonLabel },
        };
        copyButton = new Button
        {
            Content = content,
            Height = 28,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(7),
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(copyButton, UiKit.StyledTip(L10n.T("annotate.copyShortcutHint")));
        copyButton.Click += (_, _) => CopyExport();
        return copyButton;
    }

    private void RebuildInspector()
    {
        rightInspector.Children.Clear();

        // 颜色与线宽
        rightInspector.Children.Add(SectionTitle("Color & Stroke"));
        var colorRow = new WrapPanel();
        foreach (var c in Swatches)
        {
            var col = c;
            var b = new Button
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 6),
                CornerRadius = new CornerRadius(99),
                Background = new SolidColorBrush(Color.FromArgb(col.Alpha, col.Red, col.Green, col.Blue)),
                BorderBrush = col == activeColor ? Palette.BAccent : Palette.BStroke,
                BorderThickness = new Thickness(col == activeColor ? 2.5 : 1),
            };
            b.Click += (_, _) => { activeColor = col; SavePersistedToolDefaults(); RebuildInspector(); };
            colorRow.Children.Add(b);
        }
        rightInspector.Children.Add(colorRow);

        var widthSlider = new Slider { Minimum = 1, Maximum = 14, Value = activeStrokeWidth };
        widthSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                activeStrokeWidth = (float)widthSlider.Value;
                SavePersistedToolDefaults();
            }
        };
        rightInspector.Children.Add(widthSlider);

        // 样式快捷切换（虚线/箭头弯曲/打码样式/字体）
        rightInspector.Children.Add(SectionTitle("Tool Options"));
        var optRow = new WrapPanel();
        void Chip(string text, bool on, Action click)
        {
            var b = new Button
            {
                Content = new TextBlock { Text = text, FontSize = 11, Foreground = on ? Palette.BOnAccent : Palette.BText },
                Background = on ? Palette.BAccent : Palette.BCardBg,
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 3),
                Margin = new Thickness(0, 0, 4, 4),
            };
            b.Click += (_, _) => { click(); RebuildInspector(); };
            optRow.Children.Add(b);
        }
        foreach (var p in Enum.GetValues<StrokePattern>()) Chip(p.ToString(), activePattern == p, () => { activePattern = p; SavePersistedToolDefaults(); });
        foreach (var r in Enum.GetValues<RedactStyle>()) Chip(r.ToString(), activeRedact == r, () => { activeRedact = r; SavePersistedToolDefaults(); });
        foreach (var c in Enum.GetValues<ArrowCurve>()) Chip($"Arrow:{c}", activeCurve == c, () => { activeCurve = c; SavePersistedToolDefaults(); });
        rightInspector.Children.Add(optRow);

        // 开源中文字体选择器（默认霞鹜文楷）
        rightInspector.Children.Add(SectionTitle("Font (CJK Priority)"));
        var fontCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = FontRegistry.BundledFonts.Select(f => f.Label).ToList(),
            SelectedIndex = Math.Max(0, FontRegistry.BundledFonts.ToList().FindIndex(f => f.Id == activeFontId)),
        };
        fontCombo.SelectionChanged += (_, _) =>
        {
            if (fontCombo.SelectedIndex >= 0 && fontCombo.SelectedIndex < FontRegistry.BundledFonts.Count)
                activeFontId = FontRegistry.BundledFonts[fontCombo.SelectedIndex].Id;
        };
        rightInspector.Children.Add(fontCombo);

        // 旋转翻转
        rightInspector.Children.Add(SectionTitle("Transform"));
        rightInspector.Children.Add(new WrapPanel
        {
            Children =
            {
                MarginBtn("↺ 90°", () => { doc.Rotate90(false); RefreshCanvas(); }),
                MarginBtn("↻ 90°", () => { doc.Rotate90(true); RefreshCanvas(); }),
                MarginBtn("⇄ Flip H", () => { doc.Flip(true); RefreshCanvas(); }),
                MarginBtn("⇅ Flip V", () => { doc.Flip(false); RefreshCanvas(); }),
            },
        });

        // 背景美化 2.0 (Backdrop Studio)
        rightInspector.Children.Add(SectionTitle(L10n.T("annotate.bg.source")));
        var bgToggle = new CheckBox { Content = L10n.T("annotate.background"), IsChecked = doc.Background.Enabled };
        bgToggle.IsCheckedChanged += (_, _) =>
        {
            doc.Commit(() => doc.Background = doc.Background with { Enabled = bgToggle.IsChecked == true });
            RefreshCanvas();
        };
        rightInspector.Children.Add(bgToggle);

        var sourceRow = new WrapPanel();
        void AddSourceChip(BackdropSourceKind kind, string labelKey)
        {
            var on = doc.Background.Enabled && doc.Background.SourceKind == kind;
            var b = new Button
            {
                Content = new TextBlock { Text = L10n.T(labelKey), FontSize = 11, Foreground = on ? Palette.BOnAccent : Palette.BText },
                Background = on ? Palette.BAccent : Palette.BCardBg,
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 3),
                Margin = new Thickness(0, 0, 4, 4),
            };
            b.Click += (_, _) =>
            {
                doc.Commit(() => doc.Background = doc.Background with { Enabled = true, SourceKind = kind });
                RebuildInspector();
                RefreshCanvas();
            };
            sourceRow.Children.Add(b);
        }
        AddSourceChip(BackdropSourceKind.Gradient, "annotate.bg.source.gradient");
        AddSourceChip(BackdropSourceKind.Pattern, "annotate.bg.source.pattern");
        AddSourceChip(BackdropSourceKind.Wallpaper, "annotate.bg.source.wallpaper");
        AddSourceChip(BackdropSourceKind.Solid, "annotate.bg.source.solid");
        rightInspector.Children.Add(sourceRow);

        if (doc.Background.SourceKind is BackdropSourceKind.Gradient or BackdropSourceKind.Pattern)
        {
            var gradRow = new WrapPanel();
            for (var i = 0; i < AnnotateRenderer.Gradients.Length; i++)
            {
                var idx = i;
                var g = AnnotateRenderer.Gradients[i];
                var b = new Button
                {
                    Content = new TextBlock { Text = g.Name, FontSize = 10.5, Foreground = Palette.BText },
                    Background = doc.Background.GradientIndex == idx ? Palette.BSelectedBg : Palette.BCardBg,
                    BorderBrush = Palette.BStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 3),
                    Margin = new Thickness(0, 0, 4, 4),
                };
                b.Click += (_, _) =>
                {
                    doc.Commit(() => doc.Background = doc.Background with { Enabled = true, GradientIndex = idx });
                    RebuildInspector();
                    RefreshCanvas();
                };
                gradRow.Children.Add(b);
            }
            rightInspector.Children.Add(gradRow);
        }

        if (doc.Background.SourceKind == BackdropSourceKind.Pattern)
        {
            rightInspector.Children.Add(SectionTitle(L10n.T("annotate.bg.pattern")));
            var patRow = new WrapPanel();
            (BackdropPatternKind Kind, string Key)[] patterns =
            [
                (BackdropPatternKind.Dots, "annotate.bg.pattern.dots"),
                (BackdropPatternKind.Grid, "annotate.bg.pattern.grid"),
                (BackdropPatternKind.Diagonal, "annotate.bg.pattern.diagonal"),
                (BackdropPatternKind.Crosshatch, "annotate.bg.pattern.crosshatch"),
                (BackdropPatternKind.Ripples, "annotate.bg.pattern.ripples"),
                (BackdropPatternKind.Topo, "annotate.bg.pattern.topo"),
                (BackdropPatternKind.Paper, "annotate.bg.pattern.paper"),
                (BackdropPatternKind.Fluted, "annotate.bg.pattern.fluted"),
            ];
            foreach (var (pat, key) in patterns)
            {
                var on = doc.Background.Pattern == pat;
                var b = new Button
                {
                    Content = new TextBlock { Text = L10n.T(key), FontSize = 10.5, Foreground = on ? Palette.BOnAccent : Palette.BText },
                    Background = on ? Palette.BAccent : Palette.BCardBg,
                    BorderBrush = Palette.BStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 3),
                    Margin = new Thickness(0, 0, 4, 4),
                };
                b.Click += (_, _) =>
                {
                    doc.Commit(() => doc.Background = doc.Background with { Enabled = true, SourceKind = BackdropSourceKind.Pattern, Pattern = pat });
                    RebuildInspector();
                    RefreshCanvas();
                };
                patRow.Children.Add(b);
            }
            rightInspector.Children.Add(patRow);
        }
        else if (doc.Background.SourceKind == BackdropSourceKind.Solid)
        {
            var solidRow = new WrapPanel();
            foreach (var hex in AnnotateRenderer.SolidPresets)
            {
                var h = hex;
                BackdropStudioMath.TryParseHexColor(h, out var sr, out var sg, out var sb);
                var selected = string.Equals(doc.Background.SolidHex, h, StringComparison.OrdinalIgnoreCase);
                var sw = new Button
                {
                    Width = 24,
                    Height = 24,
                    Margin = new Thickness(0, 0, 6, 6),
                    CornerRadius = new CornerRadius(99),
                    Background = new SolidColorBrush(Color.FromRgb(sr, sg, sb)),
                    BorderBrush = selected ? Palette.BAccent : Palette.BStroke,
                    BorderThickness = new Thickness(selected ? 2.5 : 1),
                };
                sw.Click += (_, _) =>
                {
                    var normalized = BackdropStudioMath.NormalizeRememberedBackdropHex(h);
                    LastSolidColorUsed?.Invoke(normalized);
                    doc.Commit(() => doc.Background = doc.Background with { Enabled = true, SourceKind = BackdropSourceKind.Solid, SolidHex = normalized });
                    RebuildInspector();
                    RefreshCanvas();
                };
                solidRow.Children.Add(sw);
            }
            rightInspector.Children.Add(solidRow);
        }
        else if (doc.Background.SourceKind == BackdropSourceKind.Wallpaper)
        {
            var pickBtn = MarginBtn(L10n.T("annotate.bg.wallpaperPick"), () => _ = PickWallpaperAsync());
            rightInspector.Children.Add(pickBtn);

            rightInspector.Children.Add(SectionTitle(L10n.T("annotate.bg.wallpaperFit")));
            var fitRow = new WrapPanel();
            (WallpaperFitMode Fit, string Key)[] fits =
            [
                (WallpaperFitMode.Fill, "annotate.bg.wallpaperFit.fill"),
                (WallpaperFitMode.Fit, "annotate.bg.wallpaperFit.fit"),
                (WallpaperFitMode.Tile, "annotate.bg.wallpaperFit.tile"),
            ];
            foreach (var (fit, key) in fits)
            {
                var on = doc.Background.WallpaperFit == fit;
                var b = new Button
                {
                    Content = new TextBlock { Text = L10n.T(key), FontSize = 10.5, Foreground = on ? Palette.BOnAccent : Palette.BText },
                    Background = on ? Palette.BAccent : Palette.BCardBg,
                    BorderBrush = Palette.BStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 3),
                    Margin = new Thickness(0, 0, 4, 4),
                };
                b.Click += (_, _) =>
                {
                    doc.Commit(() => doc.Background = doc.Background with { Enabled = true, SourceKind = BackdropSourceKind.Wallpaper, WallpaperFit = fit });
                    RebuildInspector();
                    RefreshCanvas();
                };
                fitRow.Children.Add(b);
            }
            rightInspector.Children.Add(fitRow);

            rightInspector.Children.Add(SectionTitle(L10n.T("annotate.bg.wallpaperBlur")));
            var blurSlider = new Slider { Minimum = 0, Maximum = 32, Value = doc.Background.WallpaperBlur };
            blurSlider.PropertyChanged += (_, e) =>
            {
                if (e.Property == Slider.ValueProperty)
                {
                    doc.Background = doc.Background with { Enabled = true, WallpaperBlur = (float)blurSlider.Value };
                    doc.Dirty = true;
                    RefreshCanvas();
                }
            };
            rightInspector.Children.Add(blurSlider);

            rightInspector.Children.Add(SectionTitle(L10n.T("annotate.bg.wallpaperDim")));
            var dimSlider = new Slider { Minimum = 0, Maximum = 0.75, Value = doc.Background.WallpaperDim };
            dimSlider.PropertyChanged += (_, e) =>
            {
                if (e.Property == Slider.ValueProperty)
                {
                    doc.Background = doc.Background with { Enabled = true, WallpaperDim = (float)dimSlider.Value };
                    doc.Dirty = true;
                    RefreshCanvas();
                }
            };
            rightInspector.Children.Add(dimSlider);
        }

        rightInspector.Children.Add(SectionTitle(L10n.T("annotate.bg.lighting")));
        var lightRow = new WrapPanel();
        (BackdropLightingKind Kind, string Key)[] lights =
        [
            (BackdropLightingKind.None, "annotate.bg.lighting.none"),
            (BackdropLightingKind.WindowFrame, "annotate.bg.lighting.windowFrame"),
            (BackdropLightingKind.Foliage, "annotate.bg.lighting.foliage"),
            (BackdropLightingKind.Blinds, "annotate.bg.lighting.blinds"),
            (BackdropLightingKind.StudioBeam, "annotate.bg.lighting.studioBeam"),
            (BackdropLightingKind.Prism, "annotate.bg.lighting.prism"),
        ];
        foreach (var (lk, key) in lights)
        {
            var on = doc.Background.Lighting == lk;
            var b = new Button
            {
                Content = new TextBlock { Text = L10n.T(key), FontSize = 10.5, Foreground = on ? Palette.BOnAccent : Palette.BText },
                Background = on ? Palette.BAccent : Palette.BCardBg,
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 3),
                Margin = new Thickness(0, 0, 4, 4),
            };
            b.Click += (_, _) =>
            {
                doc.Commit(() => doc.Background = doc.Background with { Enabled = true, Lighting = lk });
                RebuildInspector();
                RefreshCanvas();
            };
            lightRow.Children.Add(b);
        }
        rightInspector.Children.Add(lightRow);

        rightInspector.Children.Add(SectionTitle(L10n.T("annotate.bg.aspectRatio")));
        var ratioRow = new WrapPanel();
        (BackdropAspectRatio Ratio, string Label)[] ratios =
        [
            (BackdropAspectRatio.Auto, L10n.T("annotate.bg.aspectRatio.auto")),
            (BackdropAspectRatio.Wide16x9, "16:9"),
            (BackdropAspectRatio.Classic4x3, "4:3"),
            (BackdropAspectRatio.Square1x1, "1:1"),
            (BackdropAspectRatio.Portrait3x4, "3:4"),
            (BackdropAspectRatio.Story9x16, "9:16"),
            (BackdropAspectRatio.Social191x1, "1.91:1"),
            (BackdropAspectRatio.WeChat235x1, "2.35:1"),
        ];
        foreach (var (ar, label) in ratios)
        {
            var on = doc.Background.AspectRatio == ar;
            var b = new Button
            {
                Content = new TextBlock { Text = label, FontSize = 10.5, Foreground = on ? Palette.BOnAccent : Palette.BText },
                Background = on ? Palette.BAccent : Palette.BCardBg,
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 3),
                Margin = new Thickness(0, 0, 4, 4),
            };
            b.Click += (_, _) =>
            {
                doc.Commit(() => doc.Background = doc.Background with { Enabled = true, AspectRatio = ar });
                RebuildInspector();
                RefreshCanvas();
            };
            ratioRow.Children.Add(b);
        }
        rightInspector.Children.Add(ratioRow);

        rightInspector.Children.Add(SectionTitle(L10n.T("annotate.padding")));
        var padSlider = new Slider { Minimum = 0, Maximum = 160, Value = doc.Background.Padding };
        padSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                doc.Background = doc.Background with { Padding = (int)Math.Round(padSlider.Value) };
                doc.Dirty = true;
                RefreshCanvas();
            }
        };
        rightInspector.Children.Add(padSlider);

        rightInspector.Children.Add(SectionTitle(L10n.T("annotate.bg.inset")));
        var insetSlider = new Slider { Minimum = 0, Maximum = 64, Value = doc.Background.Inset };
        insetSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                doc.Background = doc.Background with { Inset = (int)Math.Round(insetSlider.Value) };
                doc.Dirty = true;
                RefreshCanvas();
            }
        };
        rightInspector.Children.Add(insetSlider);

        rightInspector.Children.Add(SectionTitle(L10n.T("annotate.bg.cornerRadius")));
        var radiusSlider = new Slider { Minimum = 0, Maximum = 40, Value = doc.Background.CornerRadius };
        radiusSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                doc.Background = doc.Background with { CornerRadius = (int)Math.Round(radiusSlider.Value) };
                doc.Dirty = true;
                RefreshCanvas();
            }
        };
        rightInspector.Children.Add(radiusSlider);

        var chromeToggle = new CheckBox { Content = L10n.T("annotate.bg.windowChrome"), IsChecked = doc.Background.WindowChrome };
        chromeToggle.IsCheckedChanged += (_, _) =>
        {
            doc.Commit(() => doc.Background = doc.Background with { WindowChrome = chromeToggle.IsChecked == true });
            RefreshCanvas();
        };
        rightInspector.Children.Add(chromeToggle);

        var ambientToggle = new CheckBox { Content = L10n.T("annotate.bg.ambientShadow"), IsChecked = doc.Background.AmbientShadow };
        ambientToggle.IsCheckedChanged += (_, _) =>
        {
            doc.Commit(() => doc.Background = doc.Background with { AmbientShadow = ambientToggle.IsChecked == true });
            RefreshCanvas();
        };
        rightInspector.Children.Add(ambientToggle);

        // 图像调整滤镜
        rightInspector.Children.Add(SectionTitle("Image Adjust"));
        var filterWrap = new WrapPanel();
        foreach (var preset in Enum.GetValues<FilterPreset>())
        {
            var p = preset;
            filterWrap.Children.Add(MarginBtn(p.ToString(), () =>
            {
                doc.Commit(() => doc.Adjustments = doc.Adjustments with { Preset = p });
                RefreshCanvas();
            }));
        }
        rightInspector.Children.Add(filterWrap);
    }

    private void SelectTool(AnnotateTool tool)
    {
        FlushWheelTransaction();
        activeTool = tool;
        if (tool != AnnotateTool.Select)
            selectedItem = null;
        statusLabel.Text = $"Tool: {activeTool} · {doc.BaseImage.Width}×{doc.BaseImage.Height} · {doc.Items.Count} annotations";
    }

    private void RefreshCanvas()
    {
        using var rendered = AnnotateRenderer.Render(doc, includeBackground: true, selectedItemId: selectedItem?.Id);
        SkiaAvaloniaBridge.ReplaceSource(previewImage, SkiaAvaloniaBridge.ToAvaloniaBitmap(rendered));
        statusLabel.Text = $"Tool: {activeTool} · {rendered.Width}×{rendered.Height} · {doc.Items.Count} items";
    }

    private async Task PickWallpaperAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;
        doc.Commit(() => doc.Background = doc.Background with
        {
            Enabled = true,
            SourceKind = BackdropSourceKind.Wallpaper,
            WallpaperPath = path,
        });
        RebuildInspector();
        RefreshCanvas();
    }

    private SKPoint ToImagePoint(PointerEventArgs e)
    {
        var pos = e.GetPosition(previewImage);
        var w = Math.Max(1.0, previewImage.Bounds.Width);
        var h = Math.Max(1.0, previewImage.Bounds.Height);
        var layout = doc.ComputeBackdropLayout();
        var area = doc.ImageBounds;
        var canvasX = pos.X * layout.CanvasWidth / w;
        var canvasY = pos.Y * layout.CanvasHeight / h;
        return new SKPoint(
            (float)(canvasX - layout.ImageRect.X + area.Left),
            (float)(canvasY - layout.ImageRect.Y + area.Top));
    }

    private AnnotationItem? FindAnnotationAt(SKPoint pt)
    {
        const float tol = 12f;
        for (var i = doc.Items.Count - 1; i >= 0; i--)
        {
            var item = doc.Items[i];
            var hit = item switch
            {
                BoxAnnotation b => SKRect.Inflate(AnnotateRenderer.Normalize(b.Rect), tol, tol).Contains(pt),
                CounterAnnotation c => double.Hypot(pt.X - c.Center.X, pt.Y - c.Center.Y) <= 20,
                StampAnnotation s => double.Hypot(pt.X - s.Center.X, pt.Y - s.Center.Y) <= 28,
                TextAnnotation t => SKRect.Inflate(t.Bounds(), tol, tol).Contains(pt),
                LineAnnotation l => Math.Min(l.A.X, l.B.X) - tol <= pt.X && pt.X <= Math.Max(l.A.X, l.B.X) + tol
                                    && Math.Min(l.A.Y, l.B.Y) - tol <= pt.Y && pt.Y <= Math.Max(l.A.Y, l.B.Y) + tol,
                _ => false,
            };
            if (hit) return item;
        }
        return null;
    }

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(previewImage).Properties.IsLeftButtonPressed) return;
        FlushWheelTransaction();
        dragStart = ToImagePoint(e);

        if (selectedItem is TextAnnotation selText && activeTool is AnnotateTool.Select or AnnotateTool.Text)
        {
            var zone = AnnotateTextHandles.HitTest(selText, dragStart);
            if (zone != TextBoxHitZone.None)
            {
                activeTextHandle = zone;
                textResizeStartBounds = selText.Bounds();
                textResizeStartFontSize = selText.FontSize;
                textResizeStartMaxWidth = selText.MaxWidth;
                textResizeStartMinHeight = selText.MinHeight;
                textHandleMutated = false;
                dragging = true;
                return;
            }
        }

        dragging = true;

        switch (activeTool)
        {
            case AnnotateTool.Select:
                selectedItem = FindAnnotationAt(dragStart);
                dragging = false;
                RefreshCanvas();
                statusLabel.Text = selectedItem is not null
                    ? $"Selected {selectedItem.GetType().Name} · Esc to deselect"
                    : $"Tool: {activeTool} · {doc.BaseImage.Width}×{doc.BaseImage.Height} · {doc.Items.Count} items";
                break;

            case AnnotateTool.Counter:
                doc.Commit(() => doc.Items.Add(new CounterAnnotation
                {
                    Center = dragStart,
                    Number = doc.NextCounterNumber(),
                    Color = activeColor,
                    StrokeWidth = activeCounterStroke,
                    Radius = 10f + activeCounterStroke * 2f,
                }));
                dragging = false;
                RefreshCanvas();
                break;

            case AnnotateTool.Stamp:
                doc.Commit(() => doc.Items.Add(new StampAnnotation { Center = dragStart, Sticker = activeSticker, Color = activeColor }));
                dragging = false;
                RefreshCanvas();
                break;

            case AnnotateTool.Text:
                dragging = false;
                _ = PromptTextAsync(dragStart);
                break;

            case AnnotateTool.InPlaceText:
                dragging = false;
                _ = PromptInPlaceEditAsync(dragStart);
                break;

            case AnnotateTool.Pen or AnnotateTool.Highlighter:
                liveItem = new StrokeAnnotation
                {
                    Color = activeColor,
                    StrokeWidth = activeStrokeWidth,
                    Highlighter = activeTool == AnnotateTool.Highlighter,
                    Points = [dragStart],
                };
                doc.Commit(() => doc.Items.Add(liveItem));
                break;

            case AnnotateTool.Rectangle or AnnotateTool.FilledRectangle or AnnotateTool.Ellipse or AnnotateTool.Blur or AnnotateTool.Spotlight:
                liveItem = new BoxAnnotation
                {
                    Kind = activeTool switch
                    {
                        AnnotateTool.FilledRectangle => BoxKind.FilledRectangle,
                        AnnotateTool.Ellipse => BoxKind.Ellipse,
                        AnnotateTool.Blur => BoxKind.Blur,
                        AnnotateTool.Spotlight => BoxKind.Spotlight,
                        _ => BoxKind.Rectangle,
                    },
                    Rect = SKRect.Create(dragStart.X, dragStart.Y, 1, 1),
                    Color = activeColor,
                    StrokeWidth = activeStrokeWidth,
                    Pattern = activePattern,
                    Redact = activeRedact,
                    CornerRadius = activeTool switch
                    {
                        AnnotateTool.FilledRectangle => activeFilledCornerRadius,
                        AnnotateTool.Spotlight => activeSpotlightCornerRadius,
                        _ => activeRectCornerRadius,
                    },
                    BlurIntensity = activeBlurIntensity,
                    SpotlightOpacity = activeSpotlightOpacity,
                };
                doc.Commit(() => doc.Items.Add(liveItem));
                break;

            case AnnotateTool.Arrow or AnnotateTool.Line:
                liveItem = new LineAnnotation
                {
                    A = dragStart,
                    B = dragStart,
                    Arrow = activeTool == AnnotateTool.Arrow,
                    Curve = activeCurve,
                    Pattern = activePattern,
                    Color = activeColor,
                    StrokeWidth = activeStrokeWidth,
                };
                doc.Commit(() => doc.Items.Add(liveItem));
                break;

            case AnnotateTool.Magnifier:
                liveItem = new MagnifierAnnotation
                {
                    Source = dragStart,
                    Lens = dragStart,
                    Color = SKColors.White,
                    StrokeWidth = activeMagnifierStroke,
                    Zoom = activeMagnifierZoom,
                };
                doc.Commit(() => doc.Items.Add(liveItem));
                break;

            case AnnotateTool.Measure:
                liveItem = new MeasureAnnotation { A = dragStart, B = dragStart, Color = activeColor };
                doc.Commit(() => doc.Items.Add(liveItem));
                break;
        }
    }

    private void OnCanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        var cur = ToImagePoint(e);
        if (!dragging)
        {
            if (selectedItem is TextAnnotation hoverText && activeTool is AnnotateTool.Select or AnnotateTool.Text)
            {
                var zone = AnnotateTextHandles.HitTest(hoverText, cur);
                var cursorType = AnnotateTextHandles.CursorForZone(zone);
                previewImage.Cursor = cursorType is { } ct ? new Cursor(ct) : Cursor.Default;
            }
            else
            {
                previewImage.Cursor = Cursor.Default;
            }
            return;
        }

        if (activeTextHandle != TextBoxHitZone.None && selectedItem is TextAnnotation resizeText)
        {
            if (!textHandleMutated)
            {
                doc.Commit(() => { });
                textHandleMutated = true;
            }
            AnnotateTextHandles.ApplyResizeDrag(
                resizeText,
                activeTextHandle,
                textResizeStartBounds,
                textResizeStartFontSize,
                textResizeStartMaxWidth,
                textResizeStartMinHeight,
                cur);
            RefreshCanvas();
            return;
        }

        if (liveItem is null) return;
        switch (liveItem)
        {
            case StrokeAnnotation s: s.Points.Add(cur); break;
            case BoxAnnotation b: b.Rect = new SKRect(dragStart.X, dragStart.Y, cur.X, cur.Y); break;
            case LineAnnotation l: l.B = cur; break;
            case MagnifierAnnotation m: m.Lens = cur; break;
            case MeasureAnnotation ms:
                // 水平/竖直 6° 自动吸附
                if (Math.Abs(cur.Y - dragStart.Y) < Math.Abs(cur.X - dragStart.X) * 0.1) cur = new(cur.X, dragStart.Y);
                else if (Math.Abs(cur.X - dragStart.X) < Math.Abs(cur.Y - dragStart.Y) * 0.1) cur = new(dragStart.X, cur.Y);
                ms.B = cur;
                break;
        }
        RefreshCanvas();
    }

    private void OnCanvasPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        activeTextHandle = TextBoxHitZone.None;
        textHandleMutated = false;
        if (activeTool == AnnotateTool.Crop)
        {
            var end = ToImagePoint(e);
            var r = SKRectI.Round(AnnotateRenderer.Normalize(new SKRect(dragStart.X, dragStart.Y, end.X, end.Y)));
            if (r.Width > 16 && r.Height > 16)
                doc.Commit(() => doc.CropRect = r);
        }
        liveItem = null;
        RefreshCanvas();
    }

    private async Task PromptTextAsync(SKPoint origin)
    {
        var box = new TextBox { Watermark = "Enter annotation text (Ctrl+Enter to commit)", AcceptsReturn = true, Width = 340, Height = 86 };
        var result = await ShowInputDialogAsync("Text Annotation", box);
        if (string.IsNullOrWhiteSpace(result)) return;
        var created = new TextAnnotation
        {
            Origin = origin,
            Text = result,
            Color = activeColor,
            FontId = activeFontId,
            FontSize = activeFontSize,
            PillBackground = true,
        };
        doc.Commit(() => doc.Items.Add(created));
        selectedItem = doc.Items.FirstOrDefault(i => i.Id == created.Id) ?? created;
        RefreshCanvas();
    }

    private async Task PromptInPlaceEditAsync(SKPoint point)
    {
        var ocr = await LinuxOcrEngine.RecognizeAsync(doc.BaseImage);
        var hit = ocr.Lines.FirstOrDefault(l =>
            point.X >= l.Box.X - 8 && point.X <= l.Box.Right + 8 &&
            point.Y >= l.Box.Y - 8 && point.Y <= l.Box.Bottom + 8);
        var targetRect = hit is not null
            ? new SKRectI((int)hit.Box.X, (int)hit.Box.Y, (int)hit.Box.Right, (int)hit.Box.Bottom)
            : new SKRectI((int)point.X - 60, (int)point.Y - 14, (int)point.X + 60, (int)point.Y + 14);
        targetRect.Intersect(new SKRectI(0, 0, doc.BaseImage.Width, doc.BaseImage.Height));
        if (targetRect.Width < 8 || targetRect.Height < 8) return;

        var box = new TextBox { Text = hit?.Text ?? "", Width = 340 };
        var replacement = await ShowInputDialogAsync("In-Place Text Edit", box);
        if (replacement is null) return;

        // 边缘双线性补丁重建净版背景
        var patch = BuildCoonsBackgroundPatch(doc.BaseImage, targetRect);
        doc.Commit(() => doc.Items.Add(new PatchAnnotation
        {
            Rect = new SKRect(targetRect.Left, targetRect.Top, targetRect.Right, targetRect.Bottom),
            PatchPixels = patch,
            ReplacementText = replacement,
            TextColor = activeColor,
            FontId = activeFontId,
            FontSize = Math.Clamp(targetRect.Height * 0.78f, 12f, 48f),
        }));
        RefreshCanvas();
    }

    private static SKBitmap BuildCoonsBackgroundPatch(SKBitmap img, SKRectI r)
    {
        var patch = new SKBitmap(r.Width, r.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var topY = Math.Max(0, r.Top - 2);
        var botY = Math.Min(img.Height - 1, r.Bottom + 1);
        var leftX = Math.Max(0, r.Left - 2);
        var rightX = Math.Min(img.Width - 1, r.Right + 1);

        var px = new SKColor[r.Width * r.Height];
        for (var y = 0; y < r.Height; y++)
        {
            var v = r.Height > 1 ? (float)y / (r.Height - 1) : 0.5f;
            var cl = img.GetPixel(leftX, Math.Clamp(r.Top + y, 0, img.Height - 1));
            var cr = img.GetPixel(rightX, Math.Clamp(r.Top + y, 0, img.Height - 1));
            for (var x = 0; x < r.Width; x++)
            {
                var u = r.Width > 1 ? (float)x / (r.Width - 1) : 0.5f;
                var ct = img.GetPixel(Math.Clamp(r.Left + x, 0, img.Width - 1), topY);
                var cb = img.GetPixel(Math.Clamp(r.Left + x, 0, img.Width - 1), botY);
                var rr = (byte)Math.Clamp(((cl.Red * (1 - u) + cr.Red * u) + (ct.Red * (1 - v) + cb.Red * v)) * 0.5f, 0, 255);
                var gg = (byte)Math.Clamp(((cl.Green * (1 - u) + cr.Green * u) + (ct.Green * (1 - v) + cb.Green * v)) * 0.5f, 0, 255);
                var bb = (byte)Math.Clamp(((cl.Blue * (1 - u) + cr.Blue * u) + (ct.Blue * (1 - v) + cb.Blue * v)) * 0.5f, 0, 255);
                px[y * r.Width + x] = new SKColor(rr, gg, bb, 255);
            }
        }
        patch.Pixels = px;
        return patch;
    }

    private async Task AutoRedactSensitiveAsync()
    {
        var ocr = await LinuxOcrEngine.RecognizeAsync(doc.BaseImage);
        if (ocr.Lines.Count == 0)
        {
            statusLabel.Text = "Auto-redact: no OCR text detected (install tesseract for local OCR)";
            return;
        }
        var regions = SensitiveRegions.FromText(ocr.Lines, doc.BaseImage.Width, doc.BaseImage.Height);
        if (regions.Count == 0)
        {
            statusLabel.Text = "Auto-redact: no sensitive patterns found";
            return;
        }
        doc.Commit(() =>
        {
            foreach (var r in regions)
                doc.Items.Add(new BoxAnnotation { Kind = BoxKind.Blur, Redact = activeRedact, Rect = new SKRect((float)r.Box.X, (float)r.Box.Y, (float)r.Box.Right, (float)r.Box.Bottom) });
        });
        RefreshCanvas();
        statusLabel.Text = $"Auto-redacted {regions.Count} sensitive regions (Ctrl+Z to undo)";
    }

    private void AddWatermark()
    {
        FlushWheelTransaction();
        var text = WatermarkText?.Invoke() ?? "Rockshot";
        WatermarkTextUsed?.Invoke(text);
        doc.Commit(() => doc.Items.Add(new WatermarkAnnotation
        {
            Text = text,
            Style = WatermarkStyle.Tiled,
            Area = new SKRect(0, 0, doc.BaseImage.Width, doc.BaseImage.Height),
            Color = SKColors.Black,
            Opacity = activeWatermarkOpacity,
        }));
        RefreshCanvas();
    }

    private void CopyExport()
    {
        using var bmp = RenderExport();
        CopyBitmap?.Invoke(bmp);
        statusLabel.Text = $"{L10n.T("annotate.copied")} · {bmp.Width}×{bmp.Height}";
        FlashCopyFeedback();
    }

    private void FlashCopyFeedback()
    {
        if (copyButtonLabel is null) return;
        copyFlashTimer?.Stop();
        copyButtonLabel.Text = L10n.T("annotate.copied");
        copyButtonLabel.Foreground = Palette.BSuccess;
        copyFlashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        copyFlashTimer.Tick += (_, _) =>
        {
            copyFlashTimer.Stop();
            copyFlashTimer = null;
            copyButtonLabel.Text = L10n.T("annotate.copy");
            copyButtonLabel.Foreground = Palette.BText;
        };
        copyFlashTimer.Start();
    }

    private async Task SaveAsync()
    {
        if (string.IsNullOrEmpty(backingPath))
        {
            isModalOpen = true;
            IStorageFile? file;
            try
            {
                file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save Annotated Image",
                    DefaultExtension = "png",
                    SuggestedFileName = $"Rockshot_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
                });
            }
            finally
            {
                isModalOpen = false;
            }
            if (file is null) return;
            backingPath = file.Path.LocalPath;
        }
        using var bmp = RenderExport();
        ImageCodec.Save(bmp, backingPath);
        doc.Dirty = false;
        Saved?.Invoke(backingPath);
        statusLabel.Text = $"Saved: {backingPath}";
    }

    private void ShareExport()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"rockshot-share-{DateTime.Now:yyyyMMdd_HHmmss}.png");
        using var bmp = RenderExport();
        ImageCodec.Save(bmp, tmp, ImageFormat.Png);
        ShareFile?.Invoke(tmp);
    }

    private async Task<string?> ShowInputDialogAsync(string title, TextBox input)
    {
        isModalOpen = true;
        var tcs = new TaskCompletionSource<string?>();
        Window? dlg = null;
        dlg = new Window
        {
            Title = title,
            Width = 400,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Palette.BWindowBg,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 12,
                Children =
                {
                    input,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children =
                        {
                            UiKit.ActionButton("Cancel", () => { tcs.TrySetResult(null); dlg?.Close(); }, height: 30),
                            UiKit.ActionButton("OK", () => { tcs.TrySetResult(input.Text); dlg?.Close(); }, primary: true, height: 30),
                        },
                    },
                },
            },
        };
        dlg.Closed += (_, _) => tcs.TrySetResult(null);
        try
        {
            dlg.Show(this);
            return await tcs.Task;
        }
        finally
        {
            isModalOpen = false;
        }
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        var isEditingText = FocusManager?.GetFocusedElement() is TextBox;
        var hasCtrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var hasAltOrShift = e.KeyModifiers.HasFlag(KeyModifiers.Alt) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        var copyAction = AnnotateShortcutRules.ResolveCopyShortcut(
            isCtrlC: hasCtrl && !hasAltOrShift && e.Key == Key.C,
            isEnter: e.Key is Key.Enter or Key.Return,
            hasControlModifier: hasCtrl,
            hasAltOrShiftModifier: hasAltOrShift,
            hasSelectedAnnotation: selectedItem is not null,
            isEditingText: isEditingText,
            isInCropMode: activeTool == AnnotateTool.Crop,
            isModalOpen: isModalOpen);

        if (copyAction == AnnotateShortcutAction.CopyComposite)
        {
            CopyExport();
            e.Handled = true;
            return;
        }
        if (copyAction == AnnotateShortcutAction.CopyCompositeAndClose)
        {
            CopyExport();
            doc.Dirty = false;
            Close();
            e.Handled = true;
            return;
        }

        if (isEditingText || isModalOpen) return;

        if (hasCtrl)
        {
            if (e.Key == Key.Z) { PerformUndo(); e.Handled = true; return; }
            if (e.Key == Key.Y) { PerformRedo(); e.Handled = true; return; }
            if (e.Key == Key.S) { _ = SaveAsync(); e.Handled = true; return; }
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Key == Key.E) { SelectTool(AnnotateTool.InPlaceText); e.Handled = true; return; }
            return;
        }

        switch (e.Key)
        {
            case Key.V: SelectTool(AnnotateTool.Select); break;
            case Key.R: SelectTool(AnnotateTool.Rectangle); break;
            case Key.F: SelectTool(AnnotateTool.FilledRectangle); break;
            case Key.O: SelectTool(AnnotateTool.Ellipse); break;
            case Key.A: SelectTool(AnnotateTool.Arrow); break;
            case Key.L: SelectTool(AnnotateTool.Line); break;
            case Key.P: SelectTool(AnnotateTool.Pen); break;
            case Key.H: SelectTool(AnnotateTool.Highlighter); break;
            case Key.T: SelectTool(AnnotateTool.Text); break;
            case Key.N: SelectTool(AnnotateTool.Counter); break;
            case Key.B: SelectTool(AnnotateTool.Blur); break;
            case Key.S: SelectTool(AnnotateTool.Spotlight); break;
            case Key.C: SelectTool(AnnotateTool.Crop); break;
            case Key.M: SelectTool(AnnotateTool.Magnifier); break;
            case Key.U: SelectTool(AnnotateTool.Measure); break;
            case Key.Escape:
                if (selectedItem is not null) { selectedItem = null; RefreshCanvas(); }
                else Close();
                break;
        }
    }

    private static Control SectionTitle(string text) => new TextBlock
    {
        Text = text,
        FontSize = 11.5,
        FontWeight = FontWeight.SemiBold,
        Foreground = Palette.BTextMuted,
        Margin = new Thickness(0, 6, 0, 2),
    };

    private static Button MarginBtn(string text, Action onClick)
    {
        var b = UiKit.ActionButton(text, onClick, height: 26);
        b.Margin = new Thickness(0, 0, 4, 4);
        return b;
    }

    private static Control DockRight(Control c) { DockPanel.SetDock(c, Dock.Right); return c; }
}
