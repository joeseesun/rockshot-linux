/**
 * [INPUT]: 依赖 Avalonia、Translate/TranslationService & TranslationSpeechPlayer、Rockshot.Core（Config/Translate）、Theme/Palette & UiKit
 * [OUTPUT]: TranslationCard（Bob 式悬浮翻译窗：即用即走失焦关闭、Ctrl+P 钉住、Ctrl+R 重新截图、自动双向互译、同语种引导胶囊、多引擎并列对比、TTS 朗读、PDF 合并换行）
 * [POS]: 遵循 CROSS_PLATFORM.md 第 9 节 Bob 式截图翻译交互契约。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Config;
using Rockshot.Core.Translate;

namespace Rockshot.App.Translate;

internal sealed class TranslationCard : Window
{
    private readonly RockshotConfig.TranslateSection options;
    private readonly Action<string> onCopy;
    private readonly Func<Task<string?>>? resnipAsync;
    private readonly Action openSettings;

    private readonly TextBox sourceBox;
    private readonly StackPanel resultsPanel;
    private readonly WrapPanel guidanceBar;
    private readonly ComboBox targetCombo;
    private readonly Button pinBtn;

    private bool pinned;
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
        Func<Task<string?>>? resnipAsync,
        Action openSettings,
        bool autoStart = true,
        bool initialPinned = false,
        PixelPoint? initialPosition = null)
    {
        this.options = options;
        this.onCopy = onCopy;
        this.resnipAsync = resnipAsync;
        this.openSettings = openSettings;
        pinned = initialPinned;

        Title = "Rockshot Translate";
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        Width = 480;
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

        pinBtn = UiKit.IconButton(Icons.Pin, "Pin (Ctrl+P)", TogglePin, size: 28, active: pinned);
        targetCombo = new ComboBox
        {
            ItemsSource = Languages.Select(l => l.Label).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(Languages, l => string.Equals(l.Code, options.TargetLanguage, StringComparison.OrdinalIgnoreCase))),
            Height = 28,
            FontSize = 12,
        };
        var primary = L10n.IsChinese ? "zh-Hans" : "en";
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
            MaxHeight = 130,
            FontSize = 12.5,
            Background = Palette.BSidebarBg,
        };
        guidanceBar = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
        resultsPanel = new StackPanel { Spacing = 8 };

        var header = new DockPanel { Background = Brushes.Transparent };
        header.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(header).Properties.IsLeftButtonPressed && ReferenceEquals(e.Source, header))
                BeginMoveDrag(e);
        };
        var leftBtns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                pinBtn,
                UiKit.IconButton(Icons.Camera, "Resnip (Ctrl+R)", () => _ = DoResnipAsync(), size: 28),
                targetCombo,
            },
        };
        var rightBtns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                UiKit.IconButton(Icons.Volume, "Speak Translation", () => _ = TranslationSpeechPlayer.SpeakAsync(primaryResult, currentTargetCode), size: 28),
                UiKit.IconButton(Icons.Copy, "Copy (Ctrl+Enter)", () => CopyAndMaybeClose(), size: 28),
                UiKit.IconButton(Icons.Settings, "Translation Settings", () => { pinned = true; openSettings(); }, size: 28),
                UiKit.IconButton(Icons.Close, "Close (Esc)", Close, size: 28),
            },
        };
        DockPanel.SetDock(rightBtns, Dock.Right);
        header.Children.Add(rightBtns);
        header.Children.Add(leftBtns);

        var sourceTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                UiKit.ActionButton("Merge PDF Lines", () =>
                {
                    sourceBox.Text = TranslationText.MergeLineBreaks(sourceBox.Text ?? "");
                    _ = RunTranslateAsync();
                }, height: 24),
                UiKit.ActionButton("Re-translate", () => _ = RunTranslateAsync(), primary: true, height: 24),
            },
        };

        Content = new Border
        {
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    header,
                    sourceBox,
                    sourceTools,
                    guidanceBar,
                    new ScrollViewer { MaxHeight = 320, Content = resultsPanel },
                },
            },
        };

        KeyDown += OnCardKeyDown;
        Deactivated += (_, _) => { if (!pinned) Close(); };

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

    private void TogglePin()
    {
        pinned = !pinned;
        pinBtn.Background = pinned ? Palette.BAccent : Brushes.Transparent;
        pinBtn.BorderBrush = pinned ? Palette.BAccent : Palette.BStroke;
        pinBtn.Content = Palette.Icon(Icons.Pin, 14, pinned ? Palette.BOnAccent : Palette.BText);
    }

    private async Task DoResnipAsync()
    {
        if (resnipAsync is null) return;
        var next = await resnipAsync();
        if (string.IsNullOrWhiteSpace(next)) return;
        sourceBox.Text = next;
        currentTargetCode = ResolveTarget(next, options.TargetLanguage);
        await RunTranslateAsync();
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
        var copyBtn = UiKit.IconButton(Icons.Copy, "Copy", () => onCopy(body), size: 22);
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
