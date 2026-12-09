/**
 * [INPUT]: 依赖 Avalonia.Controls、Theme/Palette
 * [OUTPUT]: UiKit（零悬停抖动按钮、胶囊标签、卡片容器、自定义提示条）
 * [POS]: 全应用共享 UI 构造器，保证固定几何尺寸与克制底色过渡，避免任何 hover 跳动。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Rockshot.App.Theme;

internal static class UiKit
{
    public static Button ActionButton(string text, Action onClick, bool primary = false, string? iconPath = null, double height = 32)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrEmpty(iconPath))
            content.Children.Add(Palette.Icon(iconPath, 14, primary ? Palette.BOnAccent : Palette.BText));
        if (!string.IsNullOrEmpty(text))
            content.Children.Add(new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12.5,
                Foreground = primary ? Palette.BOnAccent : Palette.BText,
            });

        var btn = new Button
        {
            Content = content,
            Height = height,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(7),
            Background = primary ? Palette.BAccent : Palette.BCardBg,
            BorderBrush = primary ? Palette.BAccent : Palette.BStroke,
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static Button IconButton(string iconPath, string? tooltip, Action onClick, double size = 30, bool active = false)
    {
        var btn = new Button
        {
            Content = Palette.Icon(iconPath, 14, active ? Palette.BOnAccent : Palette.BText),
            Width = size,
            Height = size,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Background = active ? Palette.BAccent : Brushes.Transparent,
            BorderBrush = active ? Palette.BAccent : Palette.BStroke,
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(tooltip))
            ToolTip.SetTip(btn, StyledTip(tooltip));
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static Border StyledTip(string text) => new()
    {
        Background = Palette.BCardBg,
        BorderBrush = Palette.BStroke,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(8, 4),
        Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = Palette.BText },
    };

    public static Border Card(Control child, Thickness? padding = null) => new()
    {
        Background = Palette.BCardBg,
        BorderBrush = Palette.BStroke,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = padding ?? new Thickness(14),
        Child = child,
    };

    public static Border Pill(string text, IBrush? bg = null, IBrush? fg = null) => new()
    {
        Background = bg ?? Palette.BChipBg,
        CornerRadius = new CornerRadius(99),
        Padding = new Thickness(8, 2),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            Foreground = fg ?? Palette.BTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };
}
