/**
 * [INPUT]: 依赖 AnnotateWindow（doc/selectedItem/activeTool 与预览图）、Rockshot.Core.Annotate.AnnotateWheelRules、Infrastructure/L10n
 * [OUTPUT]: AnnotateWindow.WheelAdjust 分部（滚轮调参、450ms 合并撤销、Undo/Redo 选中重绑、0.8s 胶囊提示）
 * [POS]: Linux 版标注编辑器鼠标滚轮交互、撤销合并与 HUD 胶囊反馈实现。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Annotate;
using SkiaSharp;

namespace Rockshot.App.Annotate;

internal sealed partial class AnnotateWindow
{
    private readonly AnnotateWheelStepper wheelStepper = new();
    private AnnotateDocument.Snapshot? wheelUndoSnapshot;
    private WheelParameter? wheelUndoParam;
    private AnnotationItem? wheelUndoTarget;
    private double wheelUndoInitialValue;
    private DispatcherTimer? wheelUndoTimer;
    private DispatcherTimer? wheelHudTimer;
    private Border? wheelHudBorder;
    private Ellipse? wheelHudDot;
    private TextBlock? wheelHudLabel;
    private TextBlock? wheelHudValue;

    private Border BuildWheelHud()
    {
        wheelHudDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = Palette.BText,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0),
            IsVisible = false,
        };
        wheelHudLabel = new TextBlock
        {
            FontSize = 12,
            Foreground = Palette.BTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        wheelHudValue = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.BText,
            VerticalAlignment = VerticalAlignment.Center,
        };

        wheelHudBorder = new Border
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 22, 0, 0),
            Padding = new Thickness(12, 6),
            CornerRadius = new CornerRadius(999),
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            IsVisible = false,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { wheelHudDot, wheelHudLabel, wheelHudValue },
            },
        };
        return wheelHudBorder;
    }

    private void PerformUndo()
    {
        FlushWheelTransaction();
        var selectedId = selectedItem?.Id;
        if (!doc.Undo()) return;
        selectedItem = selectedId is { } id ? doc.Items.FirstOrDefault(i => i.Id == id) : null;
        RefreshCanvas();
    }

    private void PerformRedo()
    {
        FlushWheelTransaction();
        var selectedId = selectedItem?.Id;
        if (!doc.Redo()) return;
        selectedItem = selectedId is { } id ? doc.Items.FirstOrDefault(i => i.Id == id) : null;
        RefreshCanvas();
    }

    private void OnCanvasPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (isModalOpen) return;
        var mods = e.KeyModifiers;
        var pt = ToImagePoint(e);
        var isEditingText = FocusManager?.GetFocusedElement() is TextBox;
        var hasSelected = selectedItem is not null;
        var isPointerOverSelection = hasSelected && ReferenceEquals(FindAnnotationAt(pt), selectedItem);

        var input = new WheelInput(
            DeltaX: e.Delta.X,
            DeltaY: e.Delta.Y,
            IsControlDown: mods.HasFlag(KeyModifiers.Control),
            IsAltDown: mods.HasFlag(KeyModifiers.Alt),
            IsShiftDown: mods.HasFlag(KeyModifiers.Shift),
            IsScrollWheelAdjustEnabled: ScrollWheelAdjustEnabled?.Invoke() ?? true,
            IsEditingText: isEditingText,
            HasSelected: hasSelected,
            SelectedToolKind: ToWheelToolKind(selectedItem),
            ActiveToolKind: ToWheelToolKind(activeTool),
            IsPointerOverSelectedAnnotation: isPointerOverSelection,
            CanPan: false,
            HasExistingWatermark: doc.Items.OfType<WatermarkAnnotation>().Any());

        var decision = wheelStepper.Route(input);
        if (decision.Kind != WheelActionKind.Adjust) return;

        e.Handled = true;
        if (decision.Steps != 0 && decision.Parameter is { } param)
            ApplyWheelAdjustment(param, decision.Steps, decision.IsPreDraw);
    }

    private static WheelToolKind ToWheelToolKind(AnnotateTool tool) => tool switch
    {
        AnnotateTool.Select => WheelToolKind.Select,
        AnnotateTool.Rectangle => WheelToolKind.Rectangle,
        AnnotateTool.FilledRectangle => WheelToolKind.FilledRectangle,
        AnnotateTool.Ellipse => WheelToolKind.Ellipse,
        AnnotateTool.Arrow => WheelToolKind.Arrow,
        AnnotateTool.Line => WheelToolKind.Line,
        AnnotateTool.Pen => WheelToolKind.Pen,
        AnnotateTool.Highlighter => WheelToolKind.Highlighter,
        AnnotateTool.Text => WheelToolKind.Text,
        AnnotateTool.Counter => WheelToolKind.Counter,
        AnnotateTool.Blur => WheelToolKind.Blur,
        AnnotateTool.Spotlight => WheelToolKind.Spotlight,
        AnnotateTool.Crop => WheelToolKind.Crop,
        AnnotateTool.Magnifier => WheelToolKind.Magnifier,
        AnnotateTool.Measure => WheelToolKind.Measure,
        AnnotateTool.Stamp => WheelToolKind.Stamp,
        AnnotateTool.Watermark => WheelToolKind.Watermark,
        AnnotateTool.InPlaceText => WheelToolKind.InPlaceText,
        _ => WheelToolKind.Select,
    };

    private static WheelToolKind ToWheelToolKind(AnnotationItem? item) => item switch
    {
        BoxAnnotation { Kind: BoxKind.Rectangle } => WheelToolKind.Rectangle,
        BoxAnnotation { Kind: BoxKind.FilledRectangle } => WheelToolKind.FilledRectangle,
        BoxAnnotation { Kind: BoxKind.Ellipse } => WheelToolKind.Ellipse,
        BoxAnnotation { Kind: BoxKind.Blur } => WheelToolKind.Blur,
        BoxAnnotation { Kind: BoxKind.Spotlight } => WheelToolKind.Spotlight,
        LineAnnotation { Arrow: true } => WheelToolKind.Arrow,
        LineAnnotation => WheelToolKind.Line,
        StrokeAnnotation { Highlighter: true } => WheelToolKind.Highlighter,
        StrokeAnnotation => WheelToolKind.Pen,
        TextAnnotation => WheelToolKind.Text,
        CounterAnnotation => WheelToolKind.Counter,
        MagnifierAnnotation => WheelToolKind.Magnifier,
        MeasureAnnotation => WheelToolKind.Measure,
        StampAnnotation => WheelToolKind.Stamp,
        WatermarkAnnotation => WheelToolKind.Watermark,
        _ => WheelToolKind.Select,
    };

    private void FlushWheelTransaction()
    {
        wheelUndoTimer?.Stop();
        if (wheelUndoSnapshot is not { } snapshot || wheelUndoTarget is not { } target || wheelUndoParam is not { } param)
        {
            wheelUndoSnapshot = null;
            wheelUndoTarget = null;
            wheelUndoParam = null;
            return;
        }

        wheelUndoSnapshot = null;
        wheelUndoTarget = null;
        wheelUndoParam = null;

        var currentValue = ReadParameterValue(target, param);
        if (Math.Abs(currentValue - wheelUndoInitialValue) < 1e-4) return;

        doc.PushUndoSnapshot(snapshot);
    }

    private void BeginOrContinueWheelTransaction(AnnotationItem target, WheelParameter parameter)
    {
        if (wheelUndoSnapshot is not null
            && (!ReferenceEquals(wheelUndoTarget, target) || wheelUndoParam != parameter))
        {
            FlushWheelTransaction();
        }

        if (wheelUndoSnapshot is null)
        {
            wheelUndoSnapshot = doc.CaptureSnapshot();
            wheelUndoTarget = target;
            wheelUndoParam = parameter;
            wheelUndoInitialValue = ReadParameterValue(target, parameter);
        }

        wheelUndoTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        wheelUndoTimer.Tick -= OnWheelUndoTimerTick;
        wheelUndoTimer.Tick += OnWheelUndoTimerTick;
        wheelUndoTimer.Stop();
        wheelUndoTimer.Start();
    }

    private void OnWheelUndoTimerTick(object? sender, EventArgs e) => FlushWheelTransaction();

    private static double ReadParameterValue(AnnotationItem target, WheelParameter parameter) => (target, parameter) switch
    {
        (BoxAnnotation b, WheelParameter.CornerRadius) => b.CornerRadius,
        (BoxAnnotation b, WheelParameter.BlurIntensity) => b.BlurIntensity,
        (BoxAnnotation b, WheelParameter.SpotlightOpacity) => b.SpotlightOpacity,
        (TextAnnotation t, WheelParameter.FontSize) => t.FontSize,
        (CounterAnnotation c, WheelParameter.CounterSize) => c.Radius,
        (MagnifierAnnotation m, WheelParameter.MagnifierZoom) => m.Zoom,
        (StampAnnotation s, WheelParameter.UniformScale) => s.Scale,
        (WatermarkAnnotation w, WheelParameter.Opacity) => w.Opacity,
        (_, WheelParameter.StrokeWidth) => target.StrokeWidth,
        _ => 0,
    };

    private void ApplyWheelAdjustment(WheelParameter parameter, int steps, bool isPreDraw)
    {
        if (isPreDraw)
        {
            ApplyPreDrawWheel(parameter, steps);
            return;
        }

        var target = selectedItem;
        if (target is null && parameter == WheelParameter.Opacity)
            target = doc.Items.OfType<WatermarkAnnotation>().LastOrDefault();
        if (target is null) return;

        BeginOrContinueWheelTransaction(target, parameter);

        switch (parameter)
        {
            case WheelParameter.StrokeWidth:
            {
                var next = (float)AnnotateWheelRules.StepStroke(target.StrokeWidth, steps);
                target.StrokeWidth = next;
                if (target is MagnifierAnnotation) activeMagnifierStroke = next;
                else activeStrokeWidth = next;
                ShowWheelHud("annotate.wheel.stroke", $"{(int)Math.Round(next)} px", Math.Clamp(next, 3, 18), target.Color);
                break;
            }
            case WheelParameter.CounterSize when target is CounterAnnotation counter:
            {
                var nextStroke = (float)AnnotateWheelRules.StepStroke(counter.StrokeWidth, steps);
                counter.StrokeWidth = nextStroke;
                counter.Radius = 10f + nextStroke * 2f;
                activeCounterStroke = nextStroke;
                ShowWheelHud("annotate.wheel.counter", $"{(int)Math.Round(counter.Radius * 2)} px", Math.Clamp(counter.Radius * 0.45, 5, 18), counter.Color);
                break;
            }
            case WheelParameter.BlurIntensity when target is BoxAnnotation { Kind: BoxKind.Blur } blur:
            {
                var next = AnnotateWheelRules.StepBlurIntensity(blur.BlurIntensity, steps);
                blur.BlurIntensity = next;
                activeBlurIntensity = next;
                ShowWheelHud("annotate.wheel.blur", $"{(int)Math.Round(next * 100.0 / AnnotateWheelRules.MaxBlurIntensity)}%");
                break;
            }
            case WheelParameter.SpotlightOpacity when target is BoxAnnotation { Kind: BoxKind.Spotlight } spot:
            {
                var next = (float)AnnotateWheelRules.StepSpotlightOpacity(spot.SpotlightOpacity, steps);
                spot.SpotlightOpacity = next;
                activeSpotlightOpacity = next;
                ShowWheelHud("annotate.wheel.spotlight", $"{(int)Math.Round(next * 100)}%");
                break;
            }
            case WheelParameter.CornerRadius when target is BoxAnnotation box:
            {
                var norm = AnnotateRenderer.Normalize(box.Rect);
                var cap = Math.Max(0, Math.Min(norm.Width, norm.Height) / 2.0);
                var next = (float)AnnotateWheelRules.StepCornerRadius(box.CornerRadius, steps, cap);
                box.CornerRadius = next;
                switch (box.Kind)
                {
                    case BoxKind.FilledRectangle: activeFilledCornerRadius = next; break;
                    case BoxKind.Spotlight: activeSpotlightCornerRadius = next; break;
                    default: activeRectCornerRadius = next; break;
                }
                ShowWheelHud("annotate.wheel.cornerRadius", $"{(int)Math.Round(next)} px");
                break;
            }
            case WheelParameter.FontSize when target is TextAnnotation text:
            {
                var next = (float)AnnotateWheelRules.StepFontSize(text.FontSize, steps);
                text.FontSize = next;
                activeFontSize = next;
                ShowWheelHud("annotate.wheel.fontSize", $"{(int)Math.Round(next)} px");
                break;
            }
            case WheelParameter.MagnifierZoom when target is MagnifierAnnotation mag:
            {
                var next = (float)AnnotateWheelRules.StepMagnifierZoom(mag.Zoom, steps);
                mag.Zoom = next;
                activeMagnifierZoom = next;
                ShowWheelHud("annotate.wheel.magnifier", $"{next:0.0}×");
                break;
            }
            case WheelParameter.UniformScale when target is StampAnnotation stamp:
            {
                var baseBounds = stamp.Bounds();
                var (_, nextH) = AnnotateWheelRules.StepScaleSize(baseBounds.Width, baseBounds.Height, steps);
                stamp.Scale = Math.Clamp((float)(nextH / 48.0), 0.25f, 16f);
                var updated = stamp.Bounds();
                ShowWheelHud("annotate.wheel.scale", $"{(int)Math.Round(updated.Width)}×{(int)Math.Round(updated.Height)}");
                break;
            }
            case WheelParameter.Opacity when target is WatermarkAnnotation wm:
            {
                var next = (float)AnnotateWheelRules.StepWatermarkOpacity(wm.Opacity, steps);
                wm.Opacity = next;
                activeWatermarkOpacity = next;
                ShowWheelHud("annotate.wheel.opacity", $"{(int)Math.Round(next * 100)}%");
                break;
            }
            default:
                return;
        }

        SavePersistedToolDefaults();
        RefreshCanvas();
    }

    private void ApplyPreDrawWheel(WheelParameter parameter, int steps)
    {
        switch (parameter)
        {
            case WheelParameter.StrokeWidth:
            {
                if (activeTool == AnnotateTool.Magnifier)
                {
                    var next = (float)AnnotateWheelRules.StepStroke(activeMagnifierStroke, steps);
                    activeMagnifierStroke = next;
                    ShowWheelHud("annotate.wheel.stroke", $"{(int)Math.Round(next)} px", Math.Clamp(next, 3, 18), activeColor);
                }
                else
                {
                    var next = (float)AnnotateWheelRules.StepStroke(activeStrokeWidth, steps);
                    activeStrokeWidth = next;
                    ShowWheelHud("annotate.wheel.stroke", $"{(int)Math.Round(next)} px", Math.Clamp(next, 3, 18), activeColor);
                }
                break;
            }
            case WheelParameter.CounterSize:
            {
                var next = (float)AnnotateWheelRules.StepStroke(activeCounterStroke, steps);
                activeCounterStroke = next;
                var diameter = (int)Math.Round((10f + next * 2f) * 2f);
                ShowWheelHud("annotate.wheel.counter", $"{diameter} px", Math.Clamp(diameter * 0.22, 5, 18), activeColor);
                break;
            }
            case WheelParameter.BlurIntensity:
            {
                var next = AnnotateWheelRules.StepBlurIntensity(activeBlurIntensity, steps);
                activeBlurIntensity = next;
                ShowWheelHud("annotate.wheel.blur", $"{(int)Math.Round(next * 100.0 / AnnotateWheelRules.MaxBlurIntensity)}%");
                break;
            }
            case WheelParameter.SpotlightOpacity:
            {
                var next = (float)AnnotateWheelRules.StepSpotlightOpacity(activeSpotlightOpacity, steps);
                activeSpotlightOpacity = next;
                ShowWheelHud("annotate.wheel.spotlight", $"{(int)Math.Round(next * 100)}%");
                break;
            }
            case WheelParameter.CornerRadius:
            {
                var current = activeTool switch
                {
                    AnnotateTool.FilledRectangle => activeFilledCornerRadius,
                    AnnotateTool.Spotlight => activeSpotlightCornerRadius,
                    _ => activeRectCornerRadius,
                };
                var next = (float)AnnotateWheelRules.StepCornerRadius(current, steps, AnnotateWheelRules.MaxPreDrawCornerRadius);
                switch (activeTool)
                {
                    case AnnotateTool.FilledRectangle: activeFilledCornerRadius = next; break;
                    case AnnotateTool.Spotlight: activeSpotlightCornerRadius = next; break;
                    default: activeRectCornerRadius = next; break;
                }
                ShowWheelHud("annotate.wheel.cornerRadius", $"{(int)Math.Round(next)} px");
                break;
            }
            case WheelParameter.FontSize:
            {
                var next = (float)AnnotateWheelRules.StepFontSize(activeFontSize, steps);
                activeFontSize = next;
                ShowWheelHud("annotate.wheel.fontSize", $"{(int)Math.Round(next)} px");
                break;
            }
            case WheelParameter.MagnifierZoom:
            {
                var next = (float)AnnotateWheelRules.StepMagnifierZoom(activeMagnifierZoom, steps);
                activeMagnifierZoom = next;
                ShowWheelHud("annotate.wheel.magnifier", $"{next:0.0}×");
                break;
            }
            case WheelParameter.Opacity:
            {
                var next = (float)AnnotateWheelRules.StepWatermarkOpacity(activeWatermarkOpacity, steps);
                activeWatermarkOpacity = next;
                ShowWheelHud("annotate.wheel.opacity", $"{(int)Math.Round(next * 100)}%");
                break;
            }
        }
        SavePersistedToolDefaults();
    }

    private void ShowWheelHud(string key, string valueText, double? dotDiameter = null, SKColor? dotColor = null)
    {
        if (wheelHudBorder is null || wheelHudDot is null || wheelHudLabel is null || wheelHudValue is null) return;
        wheelHudLabel.Text = L10n.T(key);
        wheelHudValue.Text = valueText;
        if (dotDiameter is { } dot && dot > 0)
        {
            var c = dotColor ?? activeColor;
            wheelHudDot.Width = dot;
            wheelHudDot.Height = dot;
            wheelHudDot.Fill = new SolidColorBrush(Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue));
            wheelHudDot.IsVisible = true;
        }
        else
        {
            wheelHudDot.IsVisible = false;
        }
        wheelHudBorder.IsVisible = true;

        wheelHudTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        wheelHudTimer.Tick -= OnWheelHudTimerTick;
        wheelHudTimer.Tick += OnWheelHudTimerTick;
        wheelHudTimer.Stop();
        wheelHudTimer.Start();
    }

    private void OnWheelHudTimerTick(object? sender, EventArgs e)
    {
        wheelHudTimer?.Stop();
        if (wheelHudBorder is not null) wheelHudBorder.IsVisible = false;
    }
}
