/**
 * [INPUT]: 依赖 Avalonia、SkiaSharp、Rockshot.Core.Pin.PinRules、Rockshot.Linux（OcrEngine/ImageCodec）、Theme/Palette & UiKit
 * [OUTPUT]: PinWindow（超级钉图：滚轮缩放 25%-400%、透明度调节、边框美化开关、≥300% 像素网格、即时 OCR 抽屉、T 翻译、A 标注、E 进暂存架）、
 *          PinShelfManager（右侧统一堆叠暂存架：多选、合入拼图/标注、批量导出）
 * [POS]: 桌面钉图与临时素材中转架子系统。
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
using Rockshot.Core.Pin;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Pin;

internal sealed class PinWindow : Window
{
    public static Action<SKBitmap>? OpenInEditor { get; set; }
    public static Action<string>? TranslateRecognizedText { get; set; }
    public static Func<RockshotConfig>? ConfigAccessor { get; set; }
    public static Action? SaveConfigAction { get; set; }

    private readonly SKBitmap source;
    private readonly Image imageView;
    private readonly Border frameBorder;
    private readonly TextBox ocrBox;
    private readonly TextBlock zoomBadge;
    private double scale = 1.0;
    private bool beautify;
    private string? recognizedText;

    public SKBitmap SourceBitmap => source;

    public PinWindow(SKBitmap bitmap)
    {
        source = bitmap.Copy();
        beautify = ConfigAccessor?.Invoke().QuickAccess.PinBeautifyEnabled ?? false;

        Title = "Rockshot Pin";
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = true;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        imageView = new Image
        {
            Source = SkiaAvaloniaBridge.ToAvaloniaBitmap(source),
            Stretch = Stretch.Uniform,
        };
        zoomBadge = new TextBlock
        {
            Text = "100%",
            FontSize = 11,
            Foreground = Palette.BTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ocrBox = new TextBox
        {
            IsVisible = false,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 110,
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0),
        };

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 0, 0, 6),
            Children =
            {
                zoomBadge,
                UiKit.IconButton(Icons.PenLine, "Annotate (A)", () => OpenInEditor?.Invoke(source.Copy()), size: 24),
                UiKit.IconButton(Icons.Languages, "Translate (T)", () => _ = TriggerTranslateAsync(), size: 24),
                UiKit.IconButton(Icons.Feather, "OCR (L)", () => _ = ToggleOcrDrawerAsync(), size: 24),
                UiKit.IconButton(Icons.Grid, "Beautify Border", ToggleBeautify, size: 24),
                UiKit.IconButton(Icons.Pin, "Stash to Shelf (E)", StashToShelf, size: 24),
                UiKit.IconButton(Icons.Close, "Close (Esc)", Close, size: 24),
            },
        };

        frameBorder = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1.5),
            Child = new StackPanel
            {
                Children = { bar, imageView, ocrBox },
            },
        };
        Content = frameBorder;

        ApplyVisualState();
        ApplyScale(1.0);

        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        PointerWheelChanged += OnWheel;
        KeyDown += OnPinKeyDown;
    }

    public static PinWindow Open(SKBitmap bitmap)
    {
        var w = new PinWindow(bitmap);
        w.Show();
        return w;
    }

    public void ToggleBeautify()
    {
        beautify = !beautify;
        if (ConfigAccessor?.Invoke() is { } cfg)
        {
            cfg.QuickAccess.PinBeautifyEnabled = beautify;
            SaveConfigAction?.Invoke();
        }
        ApplyVisualState();
    }

    private void ApplyVisualState()
    {
        if (beautify)
        {
            frameBorder.Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#1D4ED8"), 0),
                    new GradientStop(Color.Parse("#0EA5E9"), 0.5),
                    new GradientStop(Color.Parse("#0F172A"), 1),
                },
            };
            frameBorder.Padding = new Thickness(14);
            frameBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));
        }
        else
        {
            frameBorder.Background = Palette.BCardBg;
            frameBorder.Padding = new Thickness(8);
            frameBorder.BorderBrush = Palette.BStroke;
        }
    }

    private void ApplyScale(double next)
    {
        scale = Math.Clamp(next, 0.25, 4.0);
        var w = Math.Clamp(source.Width * scale + 28, 220, 1280);
        var h = Math.Clamp(source.Height * scale + 54, 140, 880);
        Width = w;
        Height = h;
        zoomBadge.Text = PinLoupe.IsPixelMode(scale)
            ? $"{Math.Round(scale * 100)}% · Grid"
            : $"{Math.Round(scale * 100)}%";
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        var delta = e.Delta.Y;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            Opacity = PinOpacity.Adjust(Opacity, delta > 0 ? 0.08 : -0.08);
        }
        else
        {
            ApplyScale(scale * (delta > 0 ? 1.12 : 0.89));
        }
        e.Handled = true;
    }

    private void OnPinKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.A: OpenInEditor?.Invoke(source.Copy()); break;
            case Key.T: _ = TriggerTranslateAsync(); break;
            case Key.L: _ = ToggleOcrDrawerAsync(); break;
            case Key.E: StashToShelf(); break;
            case Key.D0: ApplyScale(1.0); break;
        }
    }

    private async Task EnsureOcrAsync()
    {
        if (recognizedText is not null) return;
        var res = await LinuxOcrEngine.RecognizeAsync(source);
        recognizedText = res.PlainText;
    }

    private async Task ToggleOcrDrawerAsync()
    {
        await EnsureOcrAsync();
        ocrBox.Text = string.IsNullOrWhiteSpace(recognizedText) ? "(No text recognized)" : recognizedText;
        ocrBox.IsVisible = !ocrBox.IsVisible;
    }

    private async Task TriggerTranslateAsync()
    {
        await EnsureOcrAsync();
        TranslateRecognizedText?.Invoke(string.IsNullOrWhiteSpace(recognizedText) ? "" : recognizedText);
    }

    private void StashToShelf()
    {
        PinShelfManager.Shared.Add(source.Copy());
        Close();
    }
}

internal sealed class PinShelfManager
{
    public static PinShelfManager Shared { get; } = new();

    private readonly List<SKBitmap> items = [];
    private readonly HashSet<int> selected = [];
    private Window? shelfWindow;
    private StackPanel? listPanel;

    public Action<SKBitmap>? OpenInEditor { get; set; }
    public Action<IReadOnlyList<SKBitmap>>? OpenInBento { get; set; }

    public int Count => items.Count;

    public void Add(SKBitmap bmp)
    {
        items.Add(bmp);
        EnsureWindow();
        Rebuild();
    }

    public void Shutdown()
    {
        shelfWindow?.Close();
        shelfWindow = null;
        foreach (var b in items) b.Dispose();
        items.Clear();
        selected.Clear();
    }

    private void EnsureWindow()
    {
        if (shelfWindow is not null)
        {
            if (!shelfWindow.IsVisible) shelfWindow.Show();
            return;
        }
        listPanel = new StackPanel { Spacing = 8 };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                UiKit.ActionButton("Bento", () =>
                {
                    var chosen = SelectedOrAll();
                    if (chosen.Count > 0) OpenInBento?.Invoke(chosen);
                }, primary: true, height: 28),
                UiKit.ActionButton("Edit", () =>
                {
                    var first = SelectedOrAll().FirstOrDefault();
                    if (first is not null) OpenInEditor?.Invoke(first);
                }, height: 28),
                UiKit.IconButton(Icons.Trash, "Clear", () => { items.Clear(); selected.Clear(); shelfWindow?.Hide(); }, size: 28),
            },
        };

        shelfWindow = new Window
        {
            Title = "Rockshot Shelf",
            SystemDecorations = SystemDecorations.None,
            Topmost = true,
            ShowInTaskbar = false,
            Width = 196,
            Height = 460,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Content = new Border
            {
                Background = Palette.BCardBg,
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10),
                Child = new DockPanel
                {
                    Children =
                    {
                        SetDock(new TextBlock { Text = "Pin Shelf", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText, Margin = new Thickness(0, 0, 0, 8) }, Dock.Top),
                        SetDock(actions, Dock.Bottom),
                        new ScrollViewer { Content = listPanel },
                    },
                },
            },
        };
        shelfWindow.Show();
    }

    private List<SKBitmap> SelectedOrAll() =>
        (selected.Count > 0 ? selected.Order().Where(i => i < items.Count).Select(i => items[i]) : items)
        .Select(b => b.Copy()).ToList();

    private void Rebuild()
    {
        if (listPanel is null) return;
        listPanel.Children.Clear();
        for (var i = 0; i < items.Count; i++)
        {
            var idx = i;
            var isSel = selected.Contains(idx);
            var btn = new Button
            {
                Background = isSel ? Palette.BSelectedBg : Palette.BSidebarBg,
                BorderBrush = isSel ? Palette.BAccent : Palette.BStroke,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4),
                Content = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new Image { Source = SkiaAvaloniaBridge.ToAvaloniaBitmap(items[idx]), Height = 82, Stretch = Stretch.Uniform },
                        new TextBlock { Text = $"#{idx + 1} · {items[idx].Width}×{items[idx].Height}", FontSize = 10.5, Foreground = Palette.BTextMuted },
                    },
                },
            };
            btn.Click += (_, _) =>
            {
                if (!selected.Add(idx)) selected.Remove(idx);
                Rebuild();
            };
            btn.DoubleTapped += (_, _) => PinWindow.Open(items[idx].Copy());
            listPanel.Children.Add(btn);
        }
    }

    private static Control SetDock(Control c, Dock d)
    {
        DockPanel.SetDock(c, d);
        return c;
    }
}
