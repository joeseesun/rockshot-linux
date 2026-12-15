/**
 * [INPUT]: 依赖 SkiaSharp、Rockshot.Core.Composer.MockupPreset、Annotate/AnnotateRenderer、Theme/Palette & UiKit
 * [OUTPUT]: MockupWindow（8 个跨平台 3D 倾斜预设渲染与导出）
 * [POS]: 离屏 Skia 3D 透视投影渲染器，无需 OpenGL/Vulkan 即可在 Linux X11/Wayland/Xvfb 稳定导出 3D 卡片样机。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Composer;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Annotate;

internal sealed class MockupWindow : Window
{
    private readonly SKBitmap source;
    private readonly Image preview;
    private MockupPreset current = MockupPreset.All[6]; // heroShot
    private int gradientIndex = 1;

    public MockupWindow(SKBitmap bitmap)
    {
        source = bitmap.Copy();
        Title = "Rockshot 3D Mockup";
        Width = 920;
        Height = 640;
        Background = Palette.BWindowBg;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        preview = new Image { Stretch = Stretch.Uniform };
        var presetsBar = new WrapPanel { Margin = new Thickness(12, 8) };
        foreach (var preset in MockupPreset.All)
        {
            var p = preset;
            var b = UiKit.ActionButton(p.Key, () => { current = p; Refresh(); }, height: 28);
            b.Margin = new Thickness(0, 0, 6, 6);
            presetsBar.Children.Add(b);
        }

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(12, 8),
            HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                UiKit.ActionButton("Next Backdrop", () => { gradientIndex = (gradientIndex + 1) % AnnotateRenderer.Gradients.Length; Refresh(); }, height: 30),
                UiKit.ActionButton("Copy PNG", () => { using var img = RenderCurrent(); AnnotateWindow.CopyBitmap?.Invoke(img); }, primary: true, iconPath: Icons.Copy, height: 30),
            },
        };

        var dock = new DockPanel();
        DockPanel.SetDock(presetsBar, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        dock.Children.Add(presetsBar);
        dock.Children.Add(actions);
        dock.Children.Add(new Border { Padding = new Thickness(16), Child = preview });
        Content = dock;

        Closed += (_, _) =>
        {
            SkiaAvaloniaBridge.ReplaceSource(preview, null);
            source.Dispose();
        };
        Refresh();
    }

    public static MockupWindow Open(SKBitmap bitmap)
    {
        var w = new MockupWindow(bitmap);
        w.Show();
        return w;
    }

    public SKBitmap RenderCurrent() => RenderMockup(source, current, gradientIndex);

    public static SKBitmap RenderMockup(SKBitmap src, MockupPreset preset, int gradIndex)
    {
        var pad = (int)Math.Round(preset.Padding * 1.4);
        var w = src.Width + pad * 2;
        var h = src.Height + pad * 2;
        var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);

        var grad = AnnotateRenderer.Gradients[Math.Clamp(gradIndex, 0, AnnotateRenderer.Gradients.Length - 1)];
        using var bg = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h), grad.Stops, SKShaderTileMode.Clamp),
        };
        canvas.DrawRect(0, 0, w, h, bg);

        // 使用 Skia 3D 旋转与透视矩阵投影卡片
        var m4 = SKMatrix44.CreateIdentity();
        var persp = SKMatrix44.CreateIdentity();
        persp[3, 2] = -1f / (float)Math.Max(900, Math.Max(w, h) * (1.2 + preset.Perspective * 2.0));
        m4.PostConcat(SKMatrix44.CreateRotationDegrees(1, 0, 0, (float)preset.RotationX));
        m4.PostConcat(SKMatrix44.CreateRotationDegrees(0, 1, 0, (float)preset.RotationY));
        m4.PostConcat(SKMatrix44.CreateRotationDegrees(0, 0, 1, (float)preset.RotationZ));
        m4.PostConcat(persp);

        canvas.Save();
        canvas.Translate(w / 2f, h / 2f);
        var mat = m4.Matrix;
        canvas.Concat(ref mat);
        canvas.Translate(-src.Width / 2f, -src.Height / 2f);

        var cardRect = new SKRect(0, 0, src.Width, src.Height);
        using var rr = new SKRoundRect(cardRect, 18);
        using var shadow = new SKPaint
        {
            Color = new SKColor(0, 0, 0, 130),
            ImageFilter = SKImageFilter.CreateDropShadowOnly(0, 22, 24, 24, new SKColor(0, 0, 0, 130)),
            IsAntialias = true,
        };
        canvas.DrawRoundRect(rr, shadow);
        canvas.ClipRoundRect(rr, antialias: true);
        using var imgPaint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        canvas.DrawBitmap(src, 0, 0, imgPaint);
        canvas.Restore();

        return bmp;
    }

    private void Refresh()
    {
        using var bmp = RenderCurrent();
        SkiaAvaloniaBridge.ReplaceSource(preview, SkiaAvaloniaBridge.ToAvaloniaBitmap(bmp));
    }
}
