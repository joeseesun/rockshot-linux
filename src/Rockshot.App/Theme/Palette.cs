/**
 * [INPUT]: 依赖 Avalonia.Media、Avalonia.Styling
 * [OUTPUT]: Palette（浅/深色语义令牌与同步切换）、Icons（克制风格 Lucide SVG 矢量路径，禁用闪烁星星图标）
 * [POS]: 全应用唯一视觉令牌与图标源。严格遵守零悬停抖动与自定义浮层原则。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Styling;

namespace Rockshot.App.Theme;

internal static class Palette
{
    public static bool IsDark { get; private set; }

    public static Color WindowBg => IsDark ? Color.Parse("#0B0D12") : Color.Parse("#FFFFFF");
    public static Color SidebarBg => IsDark ? Color.Parse("#11141B") : Color.Parse("#F8FAFC");
    public static Color CardBg => IsDark ? Color.Parse("#171B24") : Color.Parse("#FFFFFF");
    public static Color CardHover => IsDark ? Color.Parse("#1F2532") : Color.Parse("#F1F5F9");
    public static Color SelectedBg => IsDark ? Color.Parse("#172554") : Color.Parse("#EAF1FF");
    public static Color Text => IsDark ? Color.Parse("#F1F5F9") : Color.Parse("#0F172A");
    public static Color TextMuted => IsDark ? Color.Parse("#94A3B8") : Color.Parse("#64748B");
    public static Color Stroke => IsDark ? Color.Parse("#262D3D") : Color.Parse("#E2E8F0");
    public static Color Accent => IsDark ? Color.Parse("#3B82F6") : Color.Parse("#2563EB");
    public static Color OnAccent => Colors.White;
    public static Color Success => IsDark ? Color.Parse("#4ADE80") : Color.Parse("#16A34A");
    public static Color Warning => IsDark ? Color.Parse("#FBBF24") : Color.Parse("#D97706");
    public static Color Danger => IsDark ? Color.Parse("#F87171") : Color.Parse("#DC2626");
    public static Color ChipBg => IsDark ? Color.Parse("#232A38") : Color.Parse("#F1F5F9");

    public static SolidColorBrush BWindowBg => new(WindowBg);
    public static SolidColorBrush BSidebarBg => new(SidebarBg);
    public static SolidColorBrush BCardBg => new(CardBg);
    public static SolidColorBrush BCardHover => new(CardHover);
    public static SolidColorBrush BSelectedBg => new(SelectedBg);
    public static SolidColorBrush BText => new(Text);
    public static SolidColorBrush BTextMuted => new(TextMuted);
    public static SolidColorBrush BStroke => new(Stroke);
    public static SolidColorBrush BAccent => new(Accent);
    public static SolidColorBrush BOnAccent => new(OnAccent);
    public static SolidColorBrush BSuccess => new(Success);
    public static SolidColorBrush BWarning => new(Warning);
    public static SolidColorBrush BDanger => new(Danger);
    public static SolidColorBrush BChipBg => new(ChipBg);

    public static void Apply(Application app)
    {
        IsDark = app.ActualThemeVariant == ThemeVariant.Dark;
        app.Resources["Rs.WindowBg"] = BWindowBg;
        app.Resources["Rs.SidebarBg"] = BSidebarBg;
        app.Resources["Rs.CardBg"] = BCardBg;
        app.Resources["Rs.CardHover"] = BCardHover;
        app.Resources["Rs.Selected"] = BSelectedBg;
        app.Resources["Rs.Text"] = BText;
        app.Resources["Rs.TextMuted"] = BTextMuted;
        app.Resources["Rs.Stroke"] = BStroke;
        app.Resources["Rs.Accent"] = BAccent;
        app.Resources["Rs.OnAccent"] = BOnAccent;
        app.Resources["Rs.Success"] = BSuccess;
        app.Resources["Rs.Danger"] = BDanger;
        app.Resources["Rs.ChipBg"] = BChipBg;
    }

    /// <summary>创建 24x24 ViewBox 矢量 Lucide 图标（零缺字、跨发行版锐利）。</summary>
    public static Viewbox Icon(string svgPathData, double size = 15, IBrush? stroke = null, double thickness = 1.8)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(svgPathData),
            Stroke = stroke ?? BText,
            StrokeThickness = thickness,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = 24,
            Height = 24,
        };
        return new Viewbox
        {
            Width = size,
            Height = size,
            Child = path,
            Stretch = Stretch.Uniform,
        };
    }
}

/// <summary>Lucide 24x24 矢量图标路径常量（遵循克制设计规范，不含闪烁星星图标）。</summary>
internal static class Icons
{
    public const string Camera = "M14.5 4h-5L7 7H4a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V9a2 2 0 0 0-2-2h-3l-2.5-3z M12 10a3 3 0 1 0 0 6 3 3 0 0 0 0-6z";
    public const string Copy = "M8 8h12v12H8z M4 16H3a1 1 0 0 1-1-1V3a1 1 0 0 1 1-1h12a1 1 0 0 1 1 1v1";
    public const string Save = "M19 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11l5 5v11a2 2 0 0 1-2 2z M17 21v-8H7v8 M7 3v5h8";
    public const string Pin = "M12 17v5 M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16h14v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1h1V4H7v2h1a1 1 0 0 1 1 1z";
    public const string PenLine = "M12 20h9 M16.5 3.5a2.12 2.12 0 0 1 3 3L7 19l-4 1 1-4z";
    public const string Feather = "M20.24 12.24a6 6 0 0 0-8.49-8.49L5 10.5V19h8.5z M16 8L2 22 M17.5 15H9";
    public const string Languages = "M5 8l6 6 M4 14l6-6 2-3 M2 5h12 M7 2h1 M22 22l-5-10-5 10 M14 18h6";
    public const string Search = "M11 3a8 8 0 1 0 0 16 8 8 0 0 0 0-16z M21 21l-4.35-4.35";
    public const string Settings = "M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z";
    public const string Star = "M12 2l3.09 6.26L22 9.27l-5 4.87 1.18 6.88L12 17.77l-6.18 3.25L7 14.14 2 9.27l6.91-1.01L12 2z";
    public const string Trash = "M3 6h18 M8 6V4h8v2 M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6";
    public const string Close = "M18 6L6 18 M6 6l12 12";
    public const string RefreshCw = "M21 12a9 9 0 0 1-15.5 6.3L3 16 M3 12a9 9 0 0 1 15.5-6.3L21 8 M21 3v5h-5 M3 21v-5h5";
    public const string Cloud = "M17.5 19H9a7 7 0 1 1 6.71-9h1.79a4.5 4.5 0 1 1 0 9z";
    public const string Undo = "M3 7v6h6 M21 17a9 9 0 0 0-15-6.7L3 13";
    public const string Redo = "M21 7v6h-6 M3 17a9 9 0 0 1 15-6.7L21 13";
    public const string Video = "M23 7l-7 5 7 5V7z M3 5h11a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2z";
    public const string Grid = "M3 3h7v7H3z M14 3h7v7h-7z M14 14h7v7h-7z M3 14h7v7H3z";
    public const string Volume = "M11 5L6 9H2v6h4l5 4V5z M15.54 8.46a5 5 0 0 1 0 7.07 M19.07 4.93a10 10 0 0 1 0 14.14";
    public const string Cpu = "M4 4h16v16H4z M9 9h6v6H9z M9 1v3 M15 1v3 M9 20v3 M15 20v3 M20 9h3 M20 14h3 M1 9h3 M1 14h3";
    public const string Folder = "M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z";
    public const string Code = "M16 18l6-6-6-6 M8 6l-6 6 6 6";
    public const string Link = "M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71 M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71";
    public const string Globe = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20z M2 12h20 M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z";
    public const string PanelLeft = "M3 5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z M9 3v18";
    public const string ZoomIn = "M11 3a8 8 0 1 0 0 16 8 8 0 0 0 0-16z M21 21l-4.35-4.35 M11 8v6 M8 11h6";
    public const string ZoomOut = "M11 3a8 8 0 1 0 0 16 8 8 0 0 0 0-16z M21 21l-4.35-4.35 M8 11h6";
    public const string Tag = "M12 2H2v10l9.29 9.29a1 1 0 0 0 1.41 0l6.59-6.59a1 1 0 0 0 0-1.41z M7 7h.01";
}
