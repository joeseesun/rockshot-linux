/**
 * [INPUT]: 依赖 Avalonia、Theme/Palette & UiKit、Infrastructure/L10n、Rockshot.Core.Ocr（OcrResultSession、OcrResultPhase、OcrStructured、OcrStructuredKind）、Rockshot.Linux.LinuxSystemIntegration、SkiaSharp
 * [OUTPUT]: OcrResnipResult、OcrResultCard（可编辑 OCR 结果悬浮窗：0ms 识别中骨架态、钉住/失焦防误丢、选区感知复制、
 *           合并断行、还原原文、内置表格/代码/链接动作条与就地已复制反馈、一键原地接力 Bob 式翻译卡片）
 * [POS]: 识别文字（OCR）配置为「打开可编辑结果窗」或按住 Alt 临时反转时的结果窗；视觉与生命周期对齐 TranslationCard，
 *        所有业务状态由 Rockshot.Core.Ocr.OcrResultSession 驱动。零悬停抖动、无左竖线、无 AI 闪烁星星图标、自定义 StyledTip。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Ocr;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Ocr;

internal sealed record OcrResnipResult(
    string Text,
    OcrStructured? Structured,
    SKRectI Region,
    string? SourceAppName = null,
    bool IsQrCode = false,
    bool AutoCopied = false,
    string? ErrorMessage = null,
    SKBitmap? CapturedImage = null);

internal sealed class OcrResultCard : Window
{
    private static OcrResultCard? activeUnpinned;

    private readonly OcrResultSession session = new();
    private readonly Action<string> copyText;
    private readonly Action<string, string> copyTable;
    private readonly Action<string, PixelPoint, bool, string?, SKBitmap?> onTranslate;
    private readonly Func<Action<SKRectI, SKBitmap?>, Task<OcrResnipResult?>>? resnipAsync;
    private readonly Action? openSettings;
    private readonly Func<bool> getShowsImagePane;
    private readonly Action<bool> setShowsImagePane;

    private readonly Button pinPill;
    private readonly StackPanel pinPillContent;
    private readonly TextBlock pinLabel;
    private readonly Button imagePaneToggleBtn;
    private readonly ComparisonImagePane imagePane;
    private readonly Grid mainGrid;
    private readonly Border recognizingPanel;
    private readonly Border errorPanel;
    private readonly TextBlock errorText;
    private readonly Border editorCard;
    private readonly TextBox editorBox;
    private readonly DockPanel utilityBar;
    private readonly TextBlock charCountLabel;
    private readonly Border statusBadge;
    private readonly TextBlock statusBadgeLabel;
    private readonly Button mergeButton;
    private readonly Button restoreButton;
    private readonly Border entityBar;
    private readonly ContentControl entityIconHost;
    private readonly TextBlock entityLabel;
    private readonly WrapPanel entityActions;
    private readonly TextBlock footerHint;
    private readonly Button translateButton;
    private readonly Button copyPrimaryButton;
    private readonly TextBlock copyPrimaryLabel;

    private readonly List<DispatcherTimer> activeFlashTimers = [];
    private DispatcherTimer? copyFlashTimer;
    private SKRectI lastCaptureRegion;
    private SKBitmap? capturedBitmap;
    private string? sourceAppName;
    private bool isPinned;
    private bool isResnipping;
    private bool isClosing;
    private bool suppressTextSync;
    private bool isFlashingCopied;

    public bool IsPinned => isPinned;

    public static OcrResultCard OpenRecognizing(
        SKRectI region,
        Action<string> copyText,
        Action<string, string> copyTable,
        Action<string, PixelPoint, bool, string?, SKBitmap?> onTranslate,
        Func<Action<SKRectI, SKBitmap?>, Task<OcrResnipResult?>>? resnipAsync = null,
        Action? openSettings = null,
        string? sourceAppName = null,
        SKBitmap? capturedImage = null,
        Func<bool>? getShowsImagePane = null,
        Action<bool>? setShowsImagePane = null)
    {
        if (activeUnpinned is { isClosing: false, isPinned: false } prev && prev.session.ShouldDismissOnDeactivate(isPinned: false))
            prev.SafeClose();

        var card = new OcrResultCard(
            region, copyText, copyTable, onTranslate, resnipAsync, openSettings,
            sourceAppName, capturedImage, getShowsImagePane, setShowsImagePane);
        activeUnpinned = card;
        card.EnterRecognizingState();
        card.ShowNear(region);
        return card;
    }

    private OcrResultCard(
        SKRectI initialRegion,
        Action<string> copyText,
        Action<string, string> copyTable,
        Action<string, PixelPoint, bool, string?, SKBitmap?> onTranslate,
        Func<Action<SKRectI, SKBitmap?>, Task<OcrResnipResult?>>? resnipAsync,
        Action? openSettings,
        string? sourceAppName,
        SKBitmap? capturedImage,
        Func<bool>? getShowsImagePane,
        Action<bool>? setShowsImagePane)
    {
        lastCaptureRegion = initialRegion;
        this.copyText = copyText;
        this.copyTable = copyTable;
        this.onTranslate = onTranslate;
        this.resnipAsync = resnipAsync;
        this.openSettings = openSettings;
        this.sourceAppName = sourceAppName;
        this.getShowsImagePane = getShowsImagePane ?? (() => true);
        this.setShowsImagePane = setShowsImagePane ?? (_ => { });
        capturedBitmap = capturedImage?.Copy();

        Title = "Rockshot";
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        Width = ComparisonWindowLayout.CompactWidth;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;

        pinLabel = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        pinPillContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        pinPill = new Button
        {
            Content = pinPillContent,
            Height = 28,
            Padding = new Thickness(9, 0, 10, 0),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(pinPill, UiKit.StyledTip("Ctrl+P"));
        pinPill.Click += (_, _) => TogglePin();

        imagePaneToggleBtn = UiKit.IconButton(Icons.PanelLeft, L10n.T("ocr.toggleImagePaneHide"), ToggleImagePane, size: 28);
        imagePaneToggleBtn.Cursor = new Cursor(StandardCursorType.Hand);

        var topLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { pinPill, imagePaneToggleBtn },
        };

        var topRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (resnipAsync is not null)
        {
            var resnipBtn = UiKit.ActionButton(L10n.T("ocr.resnip"), () => _ = ResnipFlowAsync(), iconPath: Icons.Camera, height: 28);
            resnipBtn.Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(resnipBtn, UiKit.StyledTip("Ctrl+R"));
            topRight.Children.Add(resnipBtn);
        }
        if (openSettings is not null)
        {
            var gearBtn = UiKit.IconButton(Icons.Settings, L10n.T("settings.ocr"), () =>
            {
                if (session.ShouldDismissOnDeactivate(isPinned)) SafeClose();
                openSettings();
            }, size: 28);
            gearBtn.Cursor = new Cursor(StandardCursorType.Hand);
            topRight.Children.Add(gearBtn);
        }
        var closeBtn = UiKit.IconButton(Icons.Close, "Esc", SafeClose, size: 28);
        closeBtn.Cursor = new Cursor(StandardCursorType.Hand);
        topRight.Children.Add(closeBtn);

        var topBar = new Border
        {
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 10, 14, 10),
            Child = BuildTopBarDock(topLeft, topRight),
        };

        recognizingPanel = new Border
        {
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = L10n.T("ocr.recognizing"),
                        FontSize = 13,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Palette.BText,
                    },
                    new TextBlock
                    {
                        Text = L10n.T("ocr.recognizingHint"),
                        FontSize = 12,
                        Foreground = Palette.BTextMuted,
                        Margin = new Thickness(0, 4, 0, 10),
                    },
                    MakeSkeletonLine(0.92),
                    MakeSkeletonLine(0.76),
                    MakeSkeletonLine(0.54, last: true),
                },
            },
        };

        errorText = new TextBlock
        {
            FontSize = 13,
            Foreground = Palette.BDanger,
            TextWrapping = TextWrapping.Wrap,
        };
        errorPanel = new Border
        {
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            IsVisible = false,
            Child = errorText,
        };

        editorBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Palette.BText,
            CaretBrush = Palette.BText,
            FontSize = 13.5,
            MinHeight = 128,
            Padding = new Thickness(12, 10),
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(editorBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(editorBox, ScrollBarVisibility.Disabled);
        editorBox.TextChanged += (_, _) =>
        {
            if (suppressTextSync) return;
            session.UpdateText(editorBox.Text ?? string.Empty);
            RefreshUiFromSession();
        };
        editorBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty)
                UpdatePrimaryCopyLabel();
        };

        editorCard = new Border
        {
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            IsVisible = false,
            Child = editorBox,
        };

        charCountLabel = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Palette.BTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        statusBadgeLabel = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        statusBadge = new Border
        {
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Child = statusBadgeLabel,
        };
        var utilityLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { charCountLabel, statusBadge },
        };

        restoreButton = MakeActionChip(L10n.T("ocr.restoreOriginal"), RestoreOriginal, accentText: true);
        restoreButton.IsVisible = false;

        mergeButton = MakeActionChip(L10n.T("ocr.mergeLines"), MergeLineBreaks);
        ToolTip.SetTip(mergeButton, UiKit.StyledTip("Ctrl+Shift+J"));

        var utilityRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { restoreButton, mergeButton },
        };

        utilityBar = new DockPanel
        {
            Margin = new Thickness(2, 6, 0, 0),
            IsVisible = false,
        };
        DockPanel.SetDock(utilityRight, Dock.Right);
        utilityBar.Children.Add(utilityRight);
        utilityBar.Children.Add(utilityLeft);

        entityIconHost = new ContentControl
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        entityLabel = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.BText,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        entityActions = new WrapPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
        };

        var entityDock = new DockPanel();
        DockPanel.SetDock(entityActions, Dock.Right);
        entityDock.Children.Add(entityActions);
        entityDock.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Children = { entityIconHost, entityLabel },
        });
        entityBar = new Border
        {
            Background = Palette.BSidebarBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 8, 6),
            Margin = new Thickness(0, 8, 0, 0),
            IsVisible = false,
            Child = entityDock,
        };

        footerHint = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Palette.BTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 8, 0),
        };

        translateButton = UiKit.ActionButton(L10n.T("ocr.translate"), HandoffToTranslate, iconPath: Icons.Globe, height: 30);
        translateButton.Cursor = new Cursor(StandardCursorType.Hand);
        translateButton.IsEnabled = false;
        translateButton.Opacity = 0.45;
        ToolTip.SetTip(translateButton, UiKit.StyledTip("Ctrl+T"));

        copyPrimaryLabel = new TextBlock
        {
            Text = L10n.T("ocr.copyPrimary"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.BOnAccent,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        copyPrimaryButton = new Button
        {
            Content = copyPrimaryLabel,
            Height = 30,
            MinWidth = 118,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(7),
            Background = Palette.BAccent,
            BorderBrush = Palette.BAccent,
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            IsEnabled = false,
            Opacity = 0.45,
        };
        copyPrimaryButton.Click += (_, _) => CopyEffectiveAndMaybeClose();

        var bottomButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { translateButton, copyPrimaryButton },
        };

        var footerDock = new DockPanel();
        DockPanel.SetDock(bottomButtons, Dock.Right);
        footerDock.Children.Add(bottomButtons);
        footerDock.Children.Add(footerHint);

        var footerBar = new Border
        {
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 10, 14, 10),
            Child = footerDock,
        };

        imagePane = new ComparisonImagePane();
        if (capturedBitmap is not null)
            imagePane.SetImage(capturedBitmap);

        var rightPane = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto,Auto"),
        };
        var stateHost = new Grid
        {
            Children = { recognizingPanel, errorPanel, editorCard },
        };
        Grid.SetRow(stateHost, 0);
        Grid.SetRow(utilityBar, 1);
        Grid.SetRow(entityBar, 2);
        rightPane.Children.Add(stateHost);
        rightPane.Children.Add(utilityBar);
        rightPane.Children.Add(entityBar);

        mainGrid = new Grid
        {
            Margin = new Thickness(14, 12, 14, 12),
            ColumnDefinitions = new ColumnDefinitions("0,0,*"),
        };
        Grid.SetColumn(imagePane, 0);
        Grid.SetColumn(rightPane, 2);
        mainGrid.Children.Add(imagePane);
        mainGrid.Children.Add(rightPane);

        var rootDock = new DockPanel();
        DockPanel.SetDock(topBar, Dock.Top);
        DockPanel.SetDock(footerBar, Dock.Bottom);
        rootDock.Children.Add(topBar);
        rootDock.Children.Add(footerBar);
        rootDock.Children.Add(mainGrid);

        Content = new Border
        {
            Background = Palette.BWindowBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Child = rootDock,
        };

        UpdatePinVisual();
        ApplyComparisonLayout();

        AddHandler(KeyDownEvent, OnCardKeyDown, RoutingStrategies.Tunnel);
        Deactivated += OnWindowDeactivated;
        SizeChanged += (_, _) => ClampWithinWorkArea();
        Closed += (_, _) =>
        {
            isClosing = true;
            StopCopyFlash();
            StopEntityFlashTimers();
            imagePane.Dispose();
            capturedBitmap?.Dispose();
            capturedBitmap = null;
            if (ReferenceEquals(activeUnpinned, this)) activeUnpinned = null;
        };
    }

    private DockPanel BuildTopBarDock(Control left, Control right)
    {
        var topBar = new DockPanel { Background = Brushes.Transparent };
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        topBar.Children.Add(left);
        topBar.Children.Add(right);

        var dragZone = new Border
        {
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.SizeAll),
        };
        dragZone.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(dragZone).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        topBar.Children.Add(dragZone);
        return topBar;
    }

    private void ToggleImagePane()
    {
        if (capturedBitmap is null) return;
        var next = !getShowsImagePane();
        setShowsImagePane(next);
        ApplyComparisonLayout();
        ClampWithinWorkArea();
    }

    private void SetCapturedImage(SKBitmap? bitmap)
    {
        var prev = capturedBitmap;
        capturedBitmap = bitmap?.Copy();
        prev?.Dispose();
        imagePane.SetImage(capturedBitmap);
        ApplyComparisonLayout();
    }

    private void ApplyComparisonLayout()
    {
        var hasImage = capturedBitmap is not null;
        imagePaneToggleBtn.IsVisible = hasImage;
        var showDual = ComparisonWindowLayout.ShowsDualPane(hasImage, getShowsImagePane());

        imagePaneToggleBtn.Background = showDual ? Palette.BSelectedBg : Brushes.Transparent;
        imagePaneToggleBtn.BorderBrush = showDual ? Palette.BAccent : Palette.BStroke;
        imagePaneToggleBtn.Content = Palette.Icon(Icons.PanelLeft, 14, showDual ? Palette.BAccent : Palette.BText);
        ToolTip.SetTip(imagePaneToggleBtn, UiKit.StyledTip(L10n.T(showDual ? "ocr.toggleImagePaneHide" : "ocr.toggleImagePaneShow")));

        imagePane.IsVisible = showDual;
        if (showDual)
        {
            mainGrid.ColumnDefinitions = new ColumnDefinitions("1*,12,1.1*");
            SizeToContent = SizeToContent.Manual;
            Width = ComparisonWindowLayout.DualPaneWidth;
            Height = ComparisonWindowLayout.DualPaneHeight;
            editorBox.MaxHeight = double.PositiveInfinity;
        }
        else
        {
            mainGrid.ColumnDefinitions = new ColumnDefinitions("0,0,*");
            Width = ComparisonWindowLayout.CompactWidth;
            Height = double.NaN;
            SizeToContent = SizeToContent.Height;
            editorBox.MaxHeight = 280;
        }
    }

    public void EnterRecognizingState()
    {
        if (isClosing) return;
        StopCopyFlash();
        StopEntityFlashTimers();
        session.BeginRecognizing();
        suppressTextSync = true;
        editorBox.Text = string.Empty;
        suppressTextSync = false;
        RefreshUiFromSession();
    }

    public void CompleteRecognition(
        string text,
        OcrStructured? structured = null,
        bool autoCopied = false,
        bool isQrCode = false,
        string? appName = null)
    {
        if (isClosing) return;
        if (!string.IsNullOrWhiteSpace(appName)) sourceAppName = appName;
        if (string.IsNullOrWhiteSpace(text))
        {
            FailRecognition(L10n.T("ocr.noTextInline"));
            return;
        }

        session.CompleteRecognition(text, structured, autoCopied, isQrCode);
        suppressTextSync = true;
        editorBox.Text = session.CurrentText;
        suppressTextSync = false;
        RefreshUiFromSession();

        Dispatcher.UIThread.Post(() =>
        {
            if (isClosing || !IsVisible) return;
            editorBox.Focus();
            editorBox.CaretIndex = (editorBox.Text ?? string.Empty).Length;
        }, DispatcherPriority.Input);
    }

    public void FailRecognition(string message)
    {
        if (isClosing) return;
        StopCopyFlash();
        StopEntityFlashTimers();
        session.FailRecognition(message);
        RefreshUiFromSession();
    }

    public void ShowNear(SKRectI physicalRegion)
    {
        lastCaptureRegion = physicalRegion;
        Show();
        PlaceNear(physicalRegion);
        Activate();
    }

    private void PlaceNear(SKRectI physicalRegion)
    {
        var scale = RenderScaling > 0 ? RenderScaling : 1.0;
        var w = (int)Math.Round((Bounds.Width > 0 ? Bounds.Width : Width) * scale);
        var h = (int)Math.Round((Bounds.Height > 0 ? Bounds.Height : 240) * scale);
        var center = new PixelPoint(physicalRegion.Left + physicalRegion.Width / 2, physicalRegion.Top + physicalRegion.Height / 2);
        var area = Screens?.ScreenFromPoint(center)?.WorkingArea
                   ?? Screens?.Primary?.WorkingArea
                   ?? new PixelRect(0, 0, 1920, 1080);

        var x = physicalRegion.Right + 8 + w <= area.Right
            ? physicalRegion.Right + 8
            : physicalRegion.Left - 8 - w >= area.X
                ? physicalRegion.Left - 8 - w
                : Math.Clamp(physicalRegion.Left + 8, area.X, Math.Max(area.X, area.Right - w));
        var y = Math.Clamp(physicalRegion.Top, area.Y, Math.Max(area.Y, area.Bottom - h));
        Position = new PixelPoint(x, y);
    }

    private void ClampWithinWorkArea()
    {
        if (!IsVisible || isClosing) return;
        var scale = RenderScaling > 0 ? RenderScaling : 1.0;
        var w = (int)Math.Round((Bounds.Width > 0 ? Bounds.Width : Width) * scale);
        var h = (int)Math.Round((Bounds.Height > 0 ? Bounds.Height : 240) * scale);
        var center = new PixelPoint(Position.X + w / 2, Position.Y + h / 2);
        var area = Screens?.ScreenFromPoint(center)?.WorkingArea
                   ?? Screens?.Primary?.WorkingArea;
        if (area is not { } work) return;

        var clampedX = Math.Clamp(Position.X, work.X, Math.Max(work.X, work.Right - w));
        var clampedY = Math.Clamp(Position.Y, work.Y, Math.Max(work.Y, work.Bottom - h));
        if (clampedX != Position.X || clampedY != Position.Y)
            Position = new PixelPoint(clampedX, clampedY);
    }

    private void TogglePin()
    {
        isPinned = !isPinned;
        Topmost = true;
        if (isPinned && ReferenceEquals(activeUnpinned, this)) activeUnpinned = null;
        else if (!isPinned) activeUnpinned = this;
        UpdatePinVisual();
    }

    private void UpdatePinVisual()
    {
        pinPill.Background = isPinned ? Palette.BSelectedBg : Palette.BChipBg;
        pinPill.BorderBrush = isPinned ? Palette.BAccent : Palette.BStroke;
        var fg = isPinned ? Palette.BAccent : Palette.BTextMuted;
        pinLabel.Foreground = fg;
        pinLabel.Text = L10n.T(isPinned ? "ocr.pinned" : "ocr.pin");
        pinPillContent.Children.Clear();
        pinPillContent.Children.Add(Palette.Icon(Icons.Pin, 13, fg));
        pinPillContent.Children.Add(pinLabel);
        UpdateFooterHint();
    }

    private void UpdateFooterHint()
    {
        if (isPinned)
            footerHint.Text = L10n.T("ocr.footerPinnedHint");
        else if (session.HasUnsavedEdits)
            footerHint.Text = L10n.T("ocr.footerUnsavedHint");
        else
            footerHint.Text = L10n.T("ocr.footerHint");
    }

    private void RefreshUiFromSession()
    {
        recognizingPanel.IsVisible = session.Phase == OcrResultPhase.Recognizing;
        errorPanel.IsVisible = session.Phase == OcrResultPhase.Failed;
        editorCard.IsVisible = session.Phase == OcrResultPhase.Ready;
        utilityBar.IsVisible = session.Phase == OcrResultPhase.Ready;

        if (session.Phase == OcrResultPhase.Failed)
            errorText.Text = session.ErrorMessage ?? L10n.T("ocr.failed");

        if (session.Phase == OcrResultPhase.Ready)
        {
            charCountLabel.Text = string.Format(L10n.T("ocr.charCount"), session.CurrentText.Length);
            restoreButton.IsVisible = session.IsDirty;
            UpdateStatusBadge();
            RebuildEntityBar();
        }
        else
        {
            statusBadge.IsVisible = false;
            entityBar.IsVisible = false;
        }

        UpdateFooterHint();
        UpdateActionButtonsState();
    }

    private void UpdateStatusBadge()
    {
        if (session.IsDirty)
        {
            statusBadge.IsVisible = true;
            var copied = session.HasCopiedCurrentEdit;
            statusBadge.Background = copied ? Palette.BChipBg : Palette.BSelectedBg;
            statusBadgeLabel.Foreground = copied ? Palette.BSuccess : Palette.BAccent;
            statusBadgeLabel.Text = L10n.T(copied ? "ocr.badge.copied" : "ocr.badge.edited");
            return;
        }
        if (session.AutoCopiedOnArrival)
        {
            statusBadge.IsVisible = true;
            statusBadge.Background = Palette.BChipBg;
            statusBadgeLabel.Foreground = Palette.BSuccess;
            statusBadgeLabel.Text = L10n.T("ocr.badge.autoCopied");
            return;
        }
        if (session.IsQrCode)
        {
            statusBadge.IsVisible = true;
            statusBadge.Background = Palette.BChipBg;
            statusBadgeLabel.Foreground = Palette.BTextMuted;
            statusBadgeLabel.Text = L10n.T("ocr.badge.qr");
            return;
        }
        statusBadge.IsVisible = false;
    }

    private void RebuildEntityBar()
    {
        StopEntityFlashTimers();
        entityActions.Children.Clear();

        var structured = session.StructuredResult;
        var hasTable = structured?.Kind == OcrStructuredKind.Table && structured.Table is not null;
        var hasCode = structured?.Kind == OcrStructuredKind.Code && structured.Code is not null;
        var detectedUrl = session.DetectedUrl;

        if (!hasTable && !hasCode && detectedUrl is null)
        {
            entityBar.IsVisible = false;
            return;
        }

        if (hasTable && structured!.Table is { } table)
        {
            entityIconHost.Content = Palette.Icon(Icons.Grid, 13, Palette.BAccent);
            entityLabel.Text = string.Format(L10n.T("ocr.entity.table"), table.RowCount, table.ColumnCount);
            entityActions.Children.Add(MakeFlashingEntityChip(L10n.T("ocr.copyTable"), () =>
            {
                copyTable(table.Tsv, table.Html);
                session.MarkCopied();
                UpdateStatusBadge();
                UpdateFooterHint();
            }));
            entityActions.Children.Add(MakeFlashingEntityChip(L10n.T("ocr.copyMarkdown"), () =>
            {
                copyText(table.Markdown);
                session.MarkCopied();
                UpdateStatusBadge();
                UpdateFooterHint();
            }));
        }
        else if (hasCode && structured!.Code is { } code)
        {
            entityIconHost.Content = Palette.Icon(Icons.Code, 13, Palette.BAccent);
            entityLabel.Text = string.Format(L10n.T("ocr.entity.code"), code.Text.Split('\n').Length);
            entityActions.Children.Add(MakeFlashingEntityChip(L10n.T("ocr.copyCode"), () =>
            {
                copyText(code.Text);
                session.MarkCopied();
                UpdateStatusBadge();
                UpdateFooterHint();
            }));
        }
        else if (detectedUrl is not null)
        {
            entityIconHost.Content = Palette.Icon(Icons.Link, 13, Palette.BAccent);
            entityLabel.Text = L10n.T("ocr.entity.link");
        }

        if (detectedUrl is not null)
        {
            var url = detectedUrl;
            var openBtn = MakeActionChip(L10n.T("ocr.openLink"), () => LinuxSystemIntegration.OpenUrl(url), accentText: true);
            openBtn.Margin = new Thickness(4, 0, 0, 0);
            entityActions.Children.Add(openBtn);
        }

        entityBar.IsVisible = true;
    }

    private Button MakeFlashingEntityChip(string label, Action onClick)
    {
        var tb = new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            Foreground = Palette.BText,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DispatcherTimer? chipTimer = null;
        var btn = new Button
        {
            Content = tb,
            Height = 24,
            Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(6),
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Margin = new Thickness(4, 0, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        btn.Click += (_, _) =>
        {
            onClick();
            if (chipTimer is not null)
            {
                chipTimer.Stop();
                activeFlashTimers.Remove(chipTimer);
            }
            tb.Text = L10n.T("ocr.copiedInline");
            tb.Foreground = Palette.BSuccess;
            chipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            chipTimer.Tick += (_, _) =>
            {
                chipTimer.Stop();
                activeFlashTimers.Remove(chipTimer);
                chipTimer = null;
                tb.Text = label;
                tb.Foreground = Palette.BText;
            };
            activeFlashTimers.Add(chipTimer);
            chipTimer.Start();
        };
        return btn;
    }

    private static Button MakeActionChip(string label, Action onClick, bool accentText = false)
    {
        var btn = new Button
        {
            Content = new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = accentText ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = accentText ? Palette.BAccent : Palette.BText,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Height = 24,
            Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(6),
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void UpdateActionButtonsState()
    {
        var canAct = session.Phase == OcrResultPhase.Ready && !string.IsNullOrWhiteSpace(session.EffectiveText(editorBox.SelectedText));
        translateButton.IsEnabled = canAct;
        translateButton.Opacity = canAct ? 1.0 : 0.45;
        copyPrimaryButton.IsEnabled = canAct;
        copyPrimaryButton.Opacity = canAct ? 1.0 : 0.45;
        UpdatePrimaryCopyLabel();
    }

    private void UpdatePrimaryCopyLabel()
    {
        if (isFlashingCopied) return;
        var hasSelection = session.Phase == OcrResultPhase.Ready && !string.IsNullOrWhiteSpace(editorBox.SelectedText);
        copyPrimaryLabel.Text = L10n.T(hasSelection ? "ocr.copySelection" : "ocr.copyPrimary");
    }

    private void MergeLineBreaks()
    {
        if (session.Phase != OcrResultPhase.Ready) return;
        if (!session.MergeLineBreaks()) return;
        suppressTextSync = true;
        editorBox.Text = session.CurrentText;
        editorBox.CaretIndex = (editorBox.Text ?? string.Empty).Length;
        suppressTextSync = false;
        RefreshUiFromSession();
    }

    private void RestoreOriginal()
    {
        if (session.Phase != OcrResultPhase.Ready) return;
        if (!session.RestoreOriginal()) return;
        suppressTextSync = true;
        editorBox.Text = session.CurrentText;
        editorBox.CaretIndex = (editorBox.Text ?? string.Empty).Length;
        suppressTextSync = false;
        RefreshUiFromSession();
    }

    private void CopyEffectiveAndMaybeClose()
    {
        if (session.Phase != OcrResultPhase.Ready) return;
        var effective = session.EffectiveText(editorBox.SelectedText);
        if (string.IsNullOrWhiteSpace(effective)) return;

        copyText(effective);
        session.MarkCopied();
        UpdateStatusBadge();
        UpdateFooterHint();
        UpdateActionButtonsState();

        if (!isPinned)
        {
            SafeClose();
            return;
        }
        FlashPrimaryCopied();
    }

    private void FlashPrimaryCopied()
    {
        StopCopyFlash();
        isFlashingCopied = true;
        copyPrimaryLabel.Text = L10n.T("ocr.copiedInline");
        copyFlashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        copyFlashTimer.Tick += (_, _) =>
        {
            StopCopyFlash();
            UpdatePrimaryCopyLabel();
        };
        copyFlashTimer.Start();
    }

    private void StopCopyFlash()
    {
        if (copyFlashTimer is not null)
        {
            copyFlashTimer.Stop();
            copyFlashTimer = null;
        }
        isFlashingCopied = false;
    }

    private void StopEntityFlashTimers()
    {
        foreach (var t in activeFlashTimers)
            t.Stop();
        activeFlashTimers.Clear();
    }

    private void HandoffToTranslate()
    {
        if (session.Phase != OcrResultPhase.Ready) return;
        var effective = session.EffectiveText(editorBox.SelectedText);
        if (string.IsNullOrWhiteSpace(effective)) return;

        var pos = Position;
        var pinned = isPinned;
        var appName = sourceAppName;
        var handoffImage = capturedBitmap?.Copy();
        SafeClose();
        onTranslate(effective, pos, pinned, appName, handoffImage);
    }

    private async Task ResnipFlowAsync()
    {
        if (resnipAsync is null || isResnipping) return;
        isResnipping = true;
        try
        {
            Hide();
            var result = await resnipAsync((region, image) =>
            {
                if (isClosing) return;
                SetCapturedImage(image);
                EnterRecognizingState();
                if (isPinned)
                {
                    lastCaptureRegion = region;
                    Show();
                    Activate();
                }
                else
                {
                    ShowNear(region);
                }
            });
            if (isClosing) return;
            if (result is null)
            {
                Show();
                Activate();
                return;
            }
            if (result.CapturedImage is not null)
                SetCapturedImage(result.CapturedImage);
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                FailRecognition(result.ErrorMessage);
                return;
            }
            CompleteRecognition(result.Text, result.Structured, result.AutoCopied, result.IsQrCode, result.SourceAppName);
        }
        finally
        {
            isResnipping = false;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (isClosing || isResnipping) return;
        if (session.ShouldDismissOnDeactivate(isPinned))
            SafeClose();
    }

    private void OnCardKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SafeClose();
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.J)
        {
            MergeLineBreaks();
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != KeyModifiers.Control) return;
        switch (e.Key)
        {
            case Key.P:
                TogglePin();
                e.Handled = true;
                break;
            case Key.R when resnipAsync is not null:
                _ = ResnipFlowAsync();
                e.Handled = true;
                break;
            case Key.T when session.Phase == OcrResultPhase.Ready:
                HandoffToTranslate();
                e.Handled = true;
                break;
            case Key.Enter or Key.Return when session.Phase == OcrResultPhase.Ready:
                CopyEffectiveAndMaybeClose();
                e.Handled = true;
                break;
        }
    }

    private void SafeClose()
    {
        if (isClosing) return;
        isClosing = true;
        StopCopyFlash();
        StopEntityFlashTimers();
        try { Close(); } catch (InvalidOperationException) { }
    }

    private static Border MakeSkeletonLine(double widthFraction, bool last = false) => new()
    {
        Height = 10,
        HorizontalAlignment = HorizontalAlignment.Left,
        Width = Math.Round(410 * widthFraction),
        CornerRadius = new CornerRadius(5),
        Background = Palette.BChipBg,
        Margin = new Thickness(0, 0, 0, last ? 0 : 8),
    };
}
