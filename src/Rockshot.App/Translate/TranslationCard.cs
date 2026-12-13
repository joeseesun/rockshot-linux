/**
 * [INPUT]: 依赖 Avalonia、SkiaSharp、Ocr/ComparisonImagePane、Translate/TranslationService & TranslationSpeechPlayer、Rockshot.Core（Config/Ocr/Translate）、Theme/Palette & UiKit
 * [OUTPUT]: TranslationResnipResult、TranslationCard（Bob 式悬浮翻译与可折叠双栏原图对照窗：即用即走失焦关闭、Ctrl+P 钉住、Ctrl+R 重新截图、自动双向互译、同语种引导胶囊、多引擎并列对比、TTS 朗读、PDF 合并换行）
 * [POS]: 遵循 CROSS_PLATFORM.md 第 9 节 Bob 式截图翻译交互契约，与 OcrResultCard 共享 ComparisonWindowShowsImagePane 折叠偏好。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Rockshot.App.Infrastructure;
using Rockshot.App.Ocr;
using Rockshot.App.Theme;
using Rockshot.Core.Config;
using Rockshot.Core.Ocr;
using Rockshot.Core.Translate;
using SkiaSharp;

namespace Rockshot.App.Translate;

internal sealed record TranslationResnipResult(string? Text, SKBitmap? CapturedImage = null);

internal sealed class TranslationCard : Window
{
    private readonly RockshotConfig.TranslateSection options;
    private readonly Action<string> onCopy;
    private readonly Func<Action<SKBitmap?>, Task<TranslationResnipResult?>>? resnipAsync;
    private readonly Action openSettings;
    private readonly Func<bool> getShowsImagePane;
    private readonly Action<bool> setShowsImagePane;

    private readonly TextBox sourceBox;
    private readonly StackPanel resultsPanel;
    private readonly ScrollViewer resultsScroll;
    private readonly WrapPanel guidanceBar;
    private readonly ComboBox targetCombo;
    private readonly Button pinBtn;
    private readonly Button imagePaneToggleBtn;
    private readonly ComparisonImagePane imagePane;
    private readonly Grid mainGrid;
    private readonly TextBlock footerHint;
    private readonly Button copyPrimaryButton;

    private SKBitmap? capturedBitmap;
    private bool pinned;
    private bool isResnipping;
    private string currentTargetCode;
    private string primaryResult = "";
    private CancellationTokenSource? translateCts;

    private static readonly (string Code, string Label)[] Languages =
    [
        ("", "Auto (Primary ⇄ Secondary)"),
        ("zh-Hans", "简体中文"),
        ("en", "English"),
        ("ja", "日本語"),
        ("ko", "한국어"),
        ("fr", "Français"),
        ("de", "Deutsch"),
        ("es", "Español"),
    ];

    public TranslationCard(
        string sourceText,
        RockshotConfig.TranslateSection options,
        Action<string> onCopy,
        Func<Action<SKBitmap?>, Task<TranslationResnipResult?>>? resnipAsync,
        Action openSettings,
        bool autoStart = true,
        bool initialPinned = false,
        PixelPoint? initialPosition = null,
        SKBitmap? capturedImage = null,
        Func<bool>? getShowsImagePane = null,
        Action<bool>? setShowsImagePane = null)
    {
        this.options = options;
        this.onCopy = onCopy;
        this.resnipAsync = resnipAsync;
        this.openSettings = openSettings;
        this.getShowsImagePane = getShowsImagePane ?? (() => true);
        this.setShowsImagePane = setShowsImagePane ?? (_ => { });
        pinned = initialPinned;
        capturedBitmap = capturedImage?.Copy();

        Title = "Rockshot Translate";
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        CanResize = false;
        Width = ComparisonWindowLayout.CompactWidth;
        MaxHeight = 640;
        SizeToContent = SizeToContent.Height;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        if (initialPosition is { } pos)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = pos;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        currentTargetCode = ResolveTarget(sourceText, options.TargetLanguage);

        pinBtn = UiKit.IconButton(Icons.Pin, $"{L10n.T("translate.pin")} (Ctrl+P)", TogglePin, size: 28, active: pinned);
        pinBtn.Cursor = new Cursor(StandardCursorType.Hand);

        imagePaneToggleBtn = UiKit.IconButton(Icons.PanelLeft, L10n.T("ocr.toggleImagePaneHide"), ToggleImagePane, size: 28);
        imagePaneToggleBtn.Cursor = new Cursor(StandardCursorType.Hand);

        targetCombo = new ComboBox
        {
            ItemsSource = Languages.Select(l => l.Label).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(Languages, l => string.Equals(l.Code, options.TargetLanguage, StringComparison.OrdinalIgnoreCase))),
            Height = 28,
            FontSize = 12,
        };
        targetCombo.SelectionChanged += (_, _) =>
        {
            if (targetCombo.SelectedIndex < 0) return;
            var picked = Languages[targetCombo.SelectedIndex].Code;
            currentTargetCode = ResolveTarget(sourceBox?.Text ?? "", picked);
            _ = RunTranslateAsync();
        };

        sourceBox = new TextBox
        {
            Text = sourceText,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 64,
            MaxHeight = 136,
            FontSize = 12.5,
            Background = Palette.BSidebarBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(sourceBox, ScrollBarVisibility.Auto);

        guidanceBar = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        resultsPanel = new StackPanel { Spacing = 8 };
        resultsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = resultsPanel,
            Margin = new Thickness(0, 8, 0, 0),
        };

        var leftBtns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { pinBtn, imagePaneToggleBtn },
        };
        if (resnipAsync is not null)
        {
            var resnipBtn = UiKit.IconButton(Icons.Camera, $"{L10n.T("translate.resnip")} (Ctrl+R)", () => _ = DoResnipAsync(), size: 28);
            resnipBtn.Cursor = new Cursor(StandardCursorType.Hand);
            leftBtns.Children.Add(resnipBtn);
        }
        leftBtns.Children.Add(targetCombo);

        var rightBtns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                UiKit.IconButton(Icons.Volume, L10n.T("translate.speak"), () => _ = TranslationSpeechPlayer.SpeakAsync(primaryResult, currentTargetCode), size: 28),
                UiKit.IconButton(Icons.Settings, L10n.T("settings.translate"), () => { pinned = true; UpdatePinVisual(); openSettings(); }, size: 28),
                UiKit.IconButton(Icons.Close, $"{L10n.T("translate.close")} (Esc)", Close, size: 28),
            },
        };

        var headerDock = new DockPanel { Background = Brushes.Transparent };
        DockPanel.SetDock(leftBtns, Dock.Left);
        DockPanel.SetDock(rightBtns, Dock.Right);
        headerDock.Children.Add(leftBtns);
        headerDock.Children.Add(rightBtns);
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
        headerDock.Children.Add(dragZone);

        var topBar = new Border
        {
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 10, 14, 10),
            Child = headerDock,
        };

        var sourceTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                UiKit.ActionButton(L10n.T("translate.mergeLines"), () =>
                {
                    sourceBox.Text = TranslationText.MergeLineBreaks(sourceBox.Text ?? "");
                    _ = RunTranslateAsync();
                }, height: 26),
                UiKit.ActionButton(L10n.T("translate.retranslate"), () => _ = RunTranslateAsync(), primary: true, height: 26),
            },
        };

        var rightPane = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"),
        };
        Grid.SetRow(sourceBox, 0);
        Grid.SetRow(sourceTools, 1);
        Grid.SetRow(guidanceBar, 2);
        Grid.SetRow(resultsScroll, 3);
        rightPane.Children.Add(sourceBox);
        rightPane.Children.Add(sourceTools);
        rightPane.Children.Add(guidanceBar);
        rightPane.Children.Add(resultsScroll);

        imagePane = new ComparisonImagePane();
        if (capturedBitmap is not null)
            imagePane.SetImage(capturedBitmap);

        mainGrid = new Grid
        {
            Margin = new Thickness(14, 12, 14, 12),
            ColumnDefinitions = new ColumnDefinitions("0,0,*"),
        };
        Grid.SetColumn(imagePane, 0);
        Grid.SetColumn(rightPane, 2);
        mainGrid.Children.Add(imagePane);
        mainGrid.Children.Add(rightPane);

        footerHint = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Palette.BTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 8, 0),
        };
        copyPrimaryButton = UiKit.ActionButton(L10n.T("translate.copyPrimary"), CopyAndMaybeClose, primary: true, iconPath: Icons.Copy, height: 30);
        copyPrimaryButton.Cursor = new Cursor(StandardCursorType.Hand);

        var footerDock = new DockPanel();
        DockPanel.SetDock(copyPrimaryButton, Dock.Right);
        footerDock.Children.Add(copyPrimaryButton);
        footerDock.Children.Add(footerHint);

        var footerBar = new Border
        {
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 10, 14, 10),
            Child = footerDock,
        };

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

        KeyDown += OnCardKeyDown;
        SizeChanged += (_, _) => ClampWithinWorkArea();
        Deactivated += (_, _) => { if (!pinned && !isResnipping) Close(); };
        Closed += (_, _) =>
        {
            translateCts?.Cancel();
            imagePane.Dispose();
            capturedBitmap?.Dispose();
            capturedBitmap = null;
        };

        if (autoStart && !string.IsNullOrWhiteSpace(sourceText))
            _ = RunTranslateAsync();
    }

    public void EnterRecognizingState()
    {
        translateCts?.Cancel();
        primaryResult = "";
        sourceBox.Text = "";
        sourceBox.Watermark = L10n.T("translate.recognizing");
        guidanceBar.Children.Clear();
        resultsPanel.Children.Clear();
        resultsPanel.Children.Add(UiKit.Card(new TextBlock
        {
            Text = L10n.T("translate.recognizingHint"),
            FontSize = 13,
            Foreground = Palette.BTextMuted,
            TextWrapping = TextWrapping.Wrap,
        }, padding: new Thickness(12)));
    }

    public void CompleteRecognition(string text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0)
        {
            FailRecognition(L10n.T("translate.noTextInline"));
            return;
        }
        sourceBox.Watermark = null;
        sourceBox.Text = trimmed;
        currentTargetCode = ResolveTarget(trimmed, options.TargetLanguage);
        _ = RunTranslateAsync();
    }

    public void FailRecognition(string message)
    {
        translateCts?.Cancel();
        sourceBox.Watermark = null;
        resultsPanel.Children.Clear();
        resultsPanel.Children.Add(BuildEngineCard(L10n.T("translate.failed"), message, isError: true));
    }

    public void ShowResult(string text, string engineLabel = "Google")
    {
        primaryResult = text;
        resultsPanel.Children.Clear();
        resultsPanel.Children.Add(BuildEngineCard(engineLabel, text));
    }

    public void SetCapturedImage(SKBitmap? bitmap)
    {
        var prev = capturedBitmap;
        capturedBitmap = bitmap?.Copy();
        prev?.Dispose();
        imagePane.SetImage(capturedBitmap);
        ApplyComparisonLayout();
    }

    private void ToggleImagePane()
    {
        if (capturedBitmap is null) return;
        var next = !getShowsImagePane();
        setShowsImagePane(next);
        ApplyComparisonLayout();
        ClampWithinWorkArea();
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
            mainGrid.ColumnDefinitions = new ColumnDefinitions("1*,12,1.15*");
            SizeToContent = SizeToContent.Manual;
            Width = ComparisonWindowLayout.DualPaneWidth;
            Height = ComparisonWindowLayout.DualPaneHeight;
            MaxHeight = 760;
            resultsScroll.MaxHeight = double.PositiveInfinity;
        }
        else
        {
            mainGrid.ColumnDefinitions = new ColumnDefinitions("0,0,*");
            Width = ComparisonWindowLayout.CompactWidth;
            Height = double.NaN;
            MaxHeight = 640;
            SizeToContent = SizeToContent.Height;
            resultsScroll.MaxHeight = 300;
        }
    }

    private void ClampWithinWorkArea()
    {
        if (!IsVisible) return;
        var scale = RenderScaling > 0 ? RenderScaling : 1.0;
        var w = (int)Math.Round((Bounds.Width > 0 ? Bounds.Width : Width) * scale);
        var h = (int)Math.Round((Bounds.Height > 0 ? Bounds.Height : 360) * scale);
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
        pinned = !pinned;
        UpdatePinVisual();
    }

    private void UpdatePinVisual()
    {
        pinBtn.Background = pinned ? Palette.BAccent : Brushes.Transparent;
        pinBtn.BorderBrush = pinned ? Palette.BAccent : Palette.BStroke;
        pinBtn.Content = Palette.Icon(Icons.Pin, 14, pinned ? Palette.BOnAccent : Palette.BText);
        footerHint.Text = L10n.T(pinned ? "translate.footerPinnedHint" : "translate.footerHint");
    }

    private async Task DoResnipAsync()
    {
        if (resnipAsync is null || isResnipping) return;
        isResnipping = true;
        try
        {
            Hide();
            var next = await resnipAsync(img =>
            {
                SetCapturedImage(img);
                EnterRecognizingState();
                Show();
                Activate();
            });
            if (next is null)
            {
                Show();
                Activate();
                return;
            }
            if (next.CapturedImage is not null)
                SetCapturedImage(next.CapturedImage);
            if (string.IsNullOrWhiteSpace(next.Text))
            {
                FailRecognition(L10n.T("translate.noTextInline"));
                return;
            }
            CompleteRecognition(next.Text);
        }
        finally
        {
            isResnipping = false;
        }
    }

    private async Task RunTranslateAsync()
    {
        var text = (sourceBox.Text ?? "").Trim();
        if (text.Length == 0) return;

        translateCts?.Cancel();
        translateCts = new CancellationTokenSource();
        var ct = translateCts.Token;

        UpdateSameLanguageGuidance(text);
        resultsPanel.Children.Clear();
        resultsPanel.Children.Add(new TextBlock { Text = string.Format(L10n.T("translate.translating"), currentTargetCode), FontSize = 12.5, Foreground = Palette.BTextMuted });

        var engineKeys = options.EnabledEngines.Count > 0 ? options.EnabledEngines : [options.SelectedEngine];
        var tasks = engineKeys.Select(async key =>
        {
            var eng = TranslationText.ParseEngine(key);
            try
            {
                var translated = await TranslationService.TranslateWithEngineAsync(eng, text, currentTargetCode, options, token: ct);
                return (Key: key, Ok: true, Text: translated);
            }
            catch (Exception e)
            {
                return (Key: key, Ok: false, Text: e.Message);
            }
        }).ToList();

        var results = await Task.WhenAll(tasks);
        if (ct.IsCancellationRequested) return;

        resultsPanel.Children.Clear();
        primaryResult = results.FirstOrDefault(r => r.Ok).Text ?? "";
        foreach (var r in results)
            resultsPanel.Children.Add(BuildEngineCard(r.Key, r.Text, isError: !r.Ok));
    }

    private void UpdateSameLanguageGuidance(string text)
    {
        guidanceBar.Children.Clear();
        if (TranslationText.IsPredominantlyLanguage(currentTargetCode, text))
        {
            guidanceBar.Children.Add(new TextBlock
            {
                Text = "Source matches target language — switch:",
                FontSize = 11,
                Foreground = Palette.BTextMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 4),
            });
            foreach (var (code, label) in new[] { ("en", "English"), ("zh-Hans", "简体中文"), ("ja", "日本語") })
            {
                if (string.Equals(code, currentTargetCode, StringComparison.OrdinalIgnoreCase)) continue;
                var c = code;
                var b = UiKit.ActionButton(label, () => { currentTargetCode = c; _ = RunTranslateAsync(); }, height: 22);
                b.Margin = new Thickness(0, 0, 4, 4);
                guidanceBar.Children.Add(b);
            }
        }
    }

    private Control BuildEngineCard(string title, string body, bool isError = false)
    {
        var head = new DockPanel();
        var copyBtn = UiKit.IconButton(Icons.Copy, L10n.T("translate.copyItem"), () => onCopy(body), size: 22);
        copyBtn.Cursor = new Cursor(StandardCursorType.Hand);
        DockPanel.SetDock(copyBtn, Dock.Right);
        head.Children.Add(copyBtn);
        head.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = isError ? Palette.BDanger : Palette.BAccent,
            VerticalAlignment = VerticalAlignment.Center,
        });

        return UiKit.Card(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                head,
                new SelectableTextBlock
                {
                    Text = body,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13.5,
                    Foreground = isError ? Palette.BDanger : Palette.BText,
                },
            },
        }, padding: new Thickness(10));
    }

    private static string ResolveTarget(string text, string configuredTarget)
    {
        var (primary, secondary) = TranslationText.ResolveLanguagePair("system", "en", L10n.IsChinese);
        return TranslationText.ResolveTarget(configuredTarget, primary, secondary, text, L10n.IsChinese);
    }

    private void CopyAndMaybeClose()
    {
        if (!string.IsNullOrWhiteSpace(primaryResult)) onCopy(primaryResult);
        if (!pinned) Close();
    }

    private void OnCardKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.P) { TogglePin(); e.Handled = true; }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.R) { _ = DoResnipAsync(); e.Handled = true; }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Enter) { CopyAndMaybeClose(); e.Handled = true; }
    }
}
