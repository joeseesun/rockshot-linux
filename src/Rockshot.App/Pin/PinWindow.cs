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
using Avalonia.Threading;
using Rockshot.App.Annotate;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Annotate;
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

    private readonly SKBitmap cleanSource;
    private SKBitmap source;
    private readonly Image imageView;
    private readonly Grid canvasStage;
    private readonly Canvas textOverlay;
    private readonly Border frameBorder;
    private readonly StackPanel bar;
    private readonly TextBox ocrBox;
    private readonly TextBlock zoomBadge;
    private double scale = 1.0;
    private bool beautify;
    private string? recognizedText;

    private bool isAnnotating;
    private AnnotateDocument? annotateDoc;
    private AnnotateDocument.Snapshot? preAnnotateSnapshot;
    private PinAnnotateToolbarWindow? annotateToolbar;
    private AnnotateTool activeTool = AnnotateTool.Arrow;
    private SKColor activeColor = new(0xEF, 0x44, 0x44);
    private float activeStrokeWidth = 3.5f;
    private ArrowCurve activeCurve = ArrowCurve.Straight;
    private StrokePattern activePattern = StrokePattern.Solid;
    private RedactStyle activeRedact = RedactStyle.Mosaic;
    private string activeFontId = "lxgw";
    private float activeFontSize = 22f;
    private bool activeTextBold = true;
    private bool activeTextPill = true;
    private bool isDrawing;
    private bool isMovingSelection;
    private bool moveCommitted;
    private SKPoint dragStart;
    private SKPoint lastDragPoint;
    private AnnotationItem? liveItem;
    private AnnotationItem? selectedItem;
    private TextBoxHitZone activeTextHandle = TextBoxHitZone.None;
    private SKRect textResizeStartBounds;
    private float textResizeStartFontSize;
    private float? textResizeStartMaxWidth;
    private float? textResizeStartMinHeight;
    private bool textHandleMutated;
    private TextBox? inlineTextEditor;
    private TextAnnotation? editingTextItem;
    private bool editingTextIsNew;

    public SKBitmap SourceBitmap => source;
    public bool IsAnnotating => isAnnotating;

    public PinWindow(SKBitmap bitmap)
    {
        cleanSource = bitmap.Copy();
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
        textOverlay = new Canvas { IsHitTestVisible = true };
        canvasStage = new Grid
        {
            Children = { imageView, textOverlay },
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

        bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 0, 0, 6),
            Children =
            {
                zoomBadge,
                UiKit.IconButton(Icons.PenLine, L10n.T("pin.annotate"), ToggleAnnotate, size: 24),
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
                Children = { bar, canvasStage, ocrBox },
            },
        };
        Content = frameBorder;

        ApplyVisualState();
        ApplyScale(1.0);

        canvasStage.PointerPressed += OnCanvasPointerPressed;
        canvasStage.PointerMoved += OnCanvasPointerMoved;
        canvasStage.PointerReleased += OnCanvasPointerReleased;
        bar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        PointerPressed += (_, e) =>
        {
            if (!isAnnotating && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        PointerWheelChanged += OnWheel;
        KeyDown += OnPinKeyDown;
        PositionChanged += (_, _) => annotateToolbar?.Reposition(this);
        PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty) annotateToolbar?.Reposition(this);
        };
        Closed += (_, _) => DetachAnnotateToolbar();
    }

    public static PinWindow Open(SKBitmap bitmap)
    {
        var w = new PinWindow(bitmap);
        w.Show();
        return w;
    }

    public void ToggleBeautify()
    {
        if (isAnnotating) return;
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
        if (beautify && !isAnnotating)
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
        if (isAnnotating) return;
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
        if (isAnnotating)
        {
            if (inlineTextEditor is not null) return;
            var mods = e.KeyModifiers;
            if (e.Key == Key.Escape)
            {
                if (selectedItem is not null)
                {
                    selectedItem = null;
                    RefreshAnnotateCanvas();
                }
                else
                {
                    CancelAnnotate();
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter && mods == KeyModifiers.None)
            {
                CommitAnnotate();
                e.Handled = true;
                return;
            }
            if (mods.HasFlag(KeyModifiers.Control))
            {
                switch (e.Key)
                {
                    case Key.Z when mods.HasFlag(KeyModifiers.Shift):
                        if (annotateDoc?.Redo() == true) RefreshAnnotateCanvas();
                        annotateToolbar?.Sync();
                        e.Handled = true;
                        return;
                    case Key.Z:
                        if (annotateDoc?.Undo() == true) RefreshAnnotateCanvas();
                        annotateToolbar?.Sync();
                        e.Handled = true;
                        return;
                    case Key.Y:
                        if (annotateDoc?.Redo() == true) RefreshAnnotateCanvas();
                        annotateToolbar?.Sync();
                        e.Handled = true;
                        return;
                    case Key.C:
                        CommitAnnotate(copyAfter: true);
                        e.Handled = true;
                        return;
                    case Key.E:
                        OpenFullEditor();
                        e.Handled = true;
                        return;
                }
            }
            if (mods == KeyModifiers.None)
            {
                if (e.Key is Key.Delete or Key.Back && selectedItem is not null && annotateDoc is not null)
                {
                    var target = selectedItem;
                    annotateDoc.Commit(() => annotateDoc.Items.Remove(target));
                    selectedItem = null;
                    RefreshAnnotateCanvas();
                    annotateToolbar?.Sync();
                    e.Handled = true;
                    return;
                }
                var mapped = e.Key switch
                {
                    Key.V => AnnotateTool.Select,
                    Key.R => AnnotateTool.Rectangle,
                    Key.F => AnnotateTool.FilledRectangle,
                    Key.O => AnnotateTool.Ellipse,
                    Key.A => AnnotateTool.Arrow,
                    Key.L => AnnotateTool.Line,
                    Key.T => AnnotateTool.Text,
                    Key.P => AnnotateTool.Pen,
                    Key.H => AnnotateTool.Highlighter,
                    Key.B => AnnotateTool.Blur,
                    Key.S => AnnotateTool.Spotlight,
                    Key.N => AnnotateTool.Counter,
                    _ => (AnnotateTool?)null,
                };
                if (mapped is { } tool)
                {
                    CommitInlineTextEditor();
                    activeTool = tool;
                    annotateToolbar?.Sync();
                    e.Handled = true;
                    return;
                }
            }
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.E)
        {
            OpenFullEditor();
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.A: ToggleAnnotate(); break;
            case Key.T: _ = TriggerTranslateAsync(); break;
            case Key.L: _ = ToggleOcrDrawerAsync(); break;
            case Key.E: StashToShelf(); break;
            case Key.D0: ApplyScale(1.0); break;
        }
    }

    public void ToggleAnnotate()
    {
        if (isAnnotating) CommitAnnotate();
        else BeginAnnotate();
    }

    public void BeginAnnotate()
    {
        if (isAnnotating) return;
        annotateDoc ??= new AnnotateDocument(cleanSource) { Background = new BackgroundStyle(Enabled: false) };
        preAnnotateSnapshot = annotateDoc.CaptureSnapshot();
        isAnnotating = true;
        selectedItem = null;
        bar.IsVisible = false;
        ApplyVisualState();
        RefreshAnnotateCanvas();

        annotateToolbar = new PinAnnotateToolbarWindow(
            getTool: () => activeTool,
            getColor: () => activeColor,
            getStroke: () => activeStrokeWidth,
            getCurve: () => activeCurve,
            getPattern: () => activePattern,
            getRedact: () => activeRedact,
            getFontId: () => activeFontId,
            getFontSize: () => activeFontSize,
            getTextBold: () => activeTextBold,
            getTextPill: () => activeTextPill,
            canUndo: () => annotateDoc?.CanUndo ?? false,
            canRedo: () => annotateDoc?.CanRedo ?? false,
            onSelectTool: t => { CommitInlineTextEditor(); activeTool = t; },
            onSelectColor: c => activeColor = c,
            onSelectStroke: w => activeStrokeWidth = w,
            onSelectCurve: c => activeCurve = c,
            onSelectPattern: p => activePattern = p,
            onSelectRedact: r => activeRedact = r,
            onSelectFont: f => activeFontId = f,
            onSelectFontSize: s => activeFontSize = s,
            onToggleBold: () => activeTextBold = !activeTextBold,
            onTogglePill: () => activeTextPill = !activeTextPill,
            onUndo: () => { if (annotateDoc?.Undo() == true) RefreshAnnotateCanvas(); },
            onRedo: () => { if (annotateDoc?.Redo() == true) RefreshAnnotateCanvas(); },
            onOpenEditor: OpenFullEditor,
            onCopy: () => CommitAnnotate(copyAfter: true),
            onCancel: CancelAnnotate,
            onCommit: () => CommitAnnotate());
        annotateToolbar.Show();
        annotateToolbar.Reposition(this);
    }

    public void CommitAnnotate(bool copyAfter = false)
    {
        if (!isAnnotating || annotateDoc is null) return;
        CommitInlineTextEditor();
        selectedItem = null;
        var rendered = AnnotateRenderer.Render(annotateDoc, includeBackground: false);
        SwapDisplayedBitmap(rendered);
        recognizedText = null;
        DetachAnnotateToolbar();
        isAnnotating = false;
        bar.IsVisible = true;
        ApplyVisualState();
        if (copyAfter)
        {
            AnnotateWindow.CopyBitmap?.Invoke(source.Copy());
        }
    }

    public void CancelAnnotate()
    {
        if (!isAnnotating || annotateDoc is null) return;
        CancelInlineTextEditor();
        selectedItem = null;
        if (preAnnotateSnapshot is { } snap)
        {
            annotateDoc.Restore(snap);
            preAnnotateSnapshot = null;
        }
        DetachAnnotateToolbar();
        isAnnotating = false;
        bar.IsVisible = true;
        ApplyVisualState();
        imageView.Source = SkiaAvaloniaBridge.ToAvaloniaBitmap(source);
    }

    private void OpenFullEditor()
    {
        if (isAnnotating) CommitAnnotate();
        OpenInEditor?.Invoke(source.Copy());
    }

    private void DetachAnnotateToolbar()
    {
        annotateToolbar?.Close();
        annotateToolbar = null;
    }

    private void SwapDisplayedBitmap(SKBitmap next)
    {
        var old = source;
        source = next;
        imageView.Source = SkiaAvaloniaBridge.ToAvaloniaBitmap(source);
        old.Dispose();
    }

    private void RefreshAnnotateCanvas()
    {
        if (annotateDoc is null) return;
        using var rendered = AnnotateRenderer.Render(annotateDoc, includeBackground: false, selectedItemId: selectedItem?.Id);
        imageView.Source = SkiaAvaloniaBridge.ToAvaloniaBitmap(rendered);
    }

    private SKPoint ToImagePoint(PointerEventArgs e)
    {
        var pos = e.GetPosition(imageView);
        var w = Math.Max(1.0, imageView.Bounds.Width);
        var h = Math.Max(1.0, imageView.Bounds.Height);
        var iw = annotateDoc?.BaseImage.Width ?? source.Width;
        var ih = annotateDoc?.BaseImage.Height ?? source.Height;
        return new SKPoint((float)(pos.X * iw / w), (float)(pos.Y * ih / h));
    }

    private Point ToViewPoint(SKPoint imgPt)
    {
        var w = Math.Max(1.0, imageView.Bounds.Width);
        var h = Math.Max(1.0, imageView.Bounds.Height);
        var iw = Math.Max(1, annotateDoc?.BaseImage.Width ?? source.Width);
        var ih = Math.Max(1, annotateDoc?.BaseImage.Height ?? source.Height);
        return new Point(imgPt.X * w / iw, imgPt.Y * h / ih);
    }

    private AnnotationItem? FindAnnotationAt(SKPoint pt)
    {
        if (annotateDoc is null) return null;
        const float tol = 12f;
        for (var i = annotateDoc.Items.Count - 1; i >= 0; i--)
        {
            var item = annotateDoc.Items[i];
            var hit = item switch
            {
                BoxAnnotation b => SKRect.Inflate(AnnotateRenderer.Normalize(b.Rect), tol, tol).Contains(pt),
                CounterAnnotation c => double.Hypot(pt.X - c.Center.X, pt.Y - c.Center.Y) <= 20,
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
        if (!isAnnotating || annotateDoc is null) return;
        if (inlineTextEditor is not null)
        {
            CommitInlineTextEditor();
            return;
        }
        if (!e.GetCurrentPoint(imageView).Properties.IsLeftButtonPressed) return;
        e.Handled = true;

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
                isDrawing = true;
                return;
            }
        }

        switch (activeTool)
        {
            case AnnotateTool.Select:
                selectedItem = FindAnnotationAt(dragStart);
                if (e.ClickCount == 2 && selectedItem is TextAnnotation dblText)
                {
                    OpenInlineTextEditor(dblText, isNew: false);
                }
                else if (selectedItem is not null)
                {
                    isMovingSelection = true;
                    moveCommitted = false;
                    lastDragPoint = dragStart;
                    isDrawing = true;
                }
                RefreshAnnotateCanvas();
                break;

            case AnnotateTool.Text:
                var newText = new TextAnnotation
                {
                    Origin = dragStart,
                    Text = "",
                    Color = activeColor,
                    FontId = activeFontId,
                    FontSize = activeFontSize,
                    Bold = activeTextBold,
                    PillBackground = activeTextPill,
                };
                OpenInlineTextEditor(newText, isNew: true);
                break;

            case AnnotateTool.Counter:
                annotateDoc.Commit(() => annotateDoc.Items.Add(new CounterAnnotation
                {
                    Center = dragStart,
                    Number = annotateDoc.NextCounterNumber(),
                    Color = activeColor,
                    StrokeWidth = 3f,
                    Radius = 16f,
                }));
                RefreshAnnotateCanvas();
                annotateToolbar?.Sync();
                break;

            case AnnotateTool.Pen or AnnotateTool.Highlighter:
                liveItem = new StrokeAnnotation
                {
                    Color = activeColor,
                    StrokeWidth = activeStrokeWidth,
                    Highlighter = activeTool == AnnotateTool.Highlighter,
                    Points = [dragStart],
                };
                annotateDoc.Commit(() => annotateDoc.Items.Add(liveItem));
                isDrawing = true;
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
                };
                annotateDoc.Commit(() => annotateDoc.Items.Add(liveItem));
                isDrawing = true;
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
                annotateDoc.Commit(() => annotateDoc.Items.Add(liveItem));
                isDrawing = true;
                break;
        }
    }

    private void OnCanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!isAnnotating || !isDrawing) return;
        e.Handled = true;
        var cur = ToImagePoint(e);
        if (activeTextHandle != TextBoxHitZone.None && selectedItem is TextAnnotation resizeText && annotateDoc is not null)
        {
            if (!textHandleMutated)
            {
                annotateDoc.Commit(() => { });
                textHandleMutated = true;
            }
            AnnotateTextHandles.ApplyResizeDrag(
                resizeText, activeTextHandle, textResizeStartBounds,
                textResizeStartFontSize, textResizeStartMaxWidth, textResizeStartMinHeight, cur);
            RefreshAnnotateCanvas();
            return;
        }
        if (isMovingSelection && selectedItem is not null && annotateDoc is not null)
        {
            var dx = cur.X - lastDragPoint.X;
            var dy = cur.Y - lastDragPoint.Y;
            if (Math.Abs(dx) > 0.1f || Math.Abs(dy) > 0.1f)
            {
                if (!moveCommitted)
                {
                    annotateDoc.Commit(() => { });
                    moveCommitted = true;
                }
                selectedItem.Offset(dx, dy);
                lastDragPoint = cur;
                RefreshAnnotateCanvas();
            }
            return;
        }
        switch (liveItem)
        {
            case StrokeAnnotation s: s.Points.Add(cur); break;
            case BoxAnnotation b: b.Rect = new SKRect(dragStart.X, dragStart.Y, cur.X, cur.Y); break;
            case LineAnnotation l: l.B = cur; break;
        }
        RefreshAnnotateCanvas();
    }

    private void OnCanvasPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!isDrawing) return;
        isDrawing = false;
        isMovingSelection = false;
        moveCommitted = false;
        activeTextHandle = TextBoxHitZone.None;
        textHandleMutated = false;
        liveItem = null;
        annotateToolbar?.Sync();
    }

    private void OpenInlineTextEditor(TextAnnotation item, bool isNew)
    {
        CommitInlineTextEditor();
        editingTextItem = item;
        editingTextIsNew = isNew;
        var viewPos = ToViewPoint(item.Origin);
        var box = new TextBox
        {
            Text = item.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinWidth = 96,
            MaxWidth = Math.Max(140, imageView.Bounds.Width - viewPos.X - 8),
            FontSize = Math.Clamp(item.FontSize, 10, 64),
            FontWeight = item.Bold ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = new SolidColorBrush(Color.FromArgb(item.Color.Alpha, item.Color.Red, item.Color.Green, item.Color.Blue)),
            Background = new SolidColorBrush(Color.FromArgb(220, 24, 24, 27)),
            BorderBrush = Palette.BAccent,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 3, 6, 3),
        };
        Canvas.SetLeft(box, Math.Max(4, viewPos.X));
        Canvas.SetTop(box, Math.Max(4, viewPos.Y));
        box.KeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Escape)
            {
                CancelInlineTextEditor();
                ke.Handled = true;
            }
            else if (ke.Key == Key.Enter && ke.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                CommitInlineTextEditor();
                ke.Handled = true;
            }
        };
        inlineTextEditor = box;
        textOverlay.Children.Add(box);
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        });
    }

    private void CommitInlineTextEditor()
    {
        if (inlineTextEditor is not { } box || editingTextItem is not { } item || annotateDoc is null) return;
        var text = box.Text?.Trim() ?? "";
        textOverlay.Children.Remove(box);
        inlineTextEditor = null;
        editingTextItem = null;
        if (string.IsNullOrEmpty(text))
        {
            if (!editingTextIsNew)
            {
                annotateDoc.Commit(() => annotateDoc.Items.Remove(item));
            }
        }
        else if (editingTextIsNew)
        {
            item.Text = text;
            annotateDoc.Commit(() => annotateDoc.Items.Add(item));
            selectedItem = item;
        }
        else if (item.Text != text)
        {
            annotateDoc.Commit(() => item.Text = text);
            selectedItem = item;
        }
        RefreshAnnotateCanvas();
        annotateToolbar?.Sync();
    }

    private void CancelInlineTextEditor()
    {
        if (inlineTextEditor is not { } box) return;
        textOverlay.Children.Remove(box);
        inlineTextEditor = null;
        editingTextItem = null;
        RefreshAnnotateCanvas();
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
        if (isAnnotating) CommitAnnotate();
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
