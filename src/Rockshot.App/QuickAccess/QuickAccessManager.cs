/**
 * [INPUT]: 依赖 Avalonia、Capture/SavedShot、Rockshot.Core.Config.RockshotConfig、Theme/Palette & UiKit
 * [OUTPUT]: IQuickAccessActions、QuickAccessManager（角落悬浮快访浮卡栈：复制、标注、钉图、翻译、云分享、删除、悬停暂停自动关闭）
 * [POS]: 截图后的轻量即时操作入口。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Config;

namespace Rockshot.App.QuickAccess;

internal interface IQuickAccessActions
{
    void CopyShot(SavedShot shot);
    void AnnotateShot(SavedShot shot);
    void PinShot(SavedShot shot);
    void TranslateShot(SavedShot shot);
    void ShareShot(SavedShot shot);
    void DeleteShot(SavedShot shot);
    void OpenShotFolder(SavedShot shot);
}

internal sealed class QuickAccessManager
{
    private readonly Func<RockshotConfig> configAccessor;
    private readonly IQuickAccessActions actions;
    private readonly List<QuickAccessCardWindow> cards = [];

    public IReadOnlyList<Window> Cards => cards;

    public QuickAccessManager(Func<RockshotConfig> configAccessor, IQuickAccessActions actions)
    {
        this.configAccessor = configAccessor;
        this.actions = actions;
    }

    public void Add(SavedShot shot)
    {
        var cfg = configAccessor().QuickAccess;
        var card = new QuickAccessCardWindow(shot, cfg, actions, Remove);
        cards.Add(card);
        Reposition();
        card.Show();
    }

    public void RefreshFile(string path)
    {
        foreach (var c in cards.Where(c => string.Equals(c.Shot.Path, path, StringComparison.Ordinal)))
            c.ReloadThumbnail();
    }

    public void SetChromeVisible(bool visible)
    {
        foreach (var c in cards)
        {
            if (visible) c.Show();
            else c.Hide();
        }
    }

    public void CloseAll()
    {
        foreach (var c in cards.ToArray()) c.Close();
        cards.Clear();
    }

    private void Remove(QuickAccessCardWindow card)
    {
        cards.Remove(card);
        Reposition();
    }

    private void Reposition()
    {
        var cfg = configAccessor().QuickAccess;
        const int cardW = 296;
        const int cardH = 210;
        const int margin = 20;
        const int gap = 12;

        // 默认主屏 1920x1080 兜底；打开后按 Screens 校正
        var work = new PixelRect(0, 0, 1920, 1080);
        if (cards.FirstOrDefault()?.Screens?.Primary is { } scr)
            work = scr.WorkingArea;

        for (var i = 0; i < cards.Count; i++)
        {
            var x = cfg.Position is QuickAccessPosition.TopLeading or QuickAccessPosition.BottomLeading
                ? work.X + margin
                : work.Right - cardW - margin;
            var y = cfg.Position is QuickAccessPosition.TopLeading or QuickAccessPosition.TopTrailing
                ? work.Y + margin + i * (cardH + gap)
                : work.Bottom - cardH - margin - i * (cardH + gap);
            cards[i].Position = new PixelPoint(x, Math.Max(work.Y + margin, y));
        }
    }

    private sealed class QuickAccessCardWindow : Window
    {
        private readonly Image thumb;
        private readonly DispatcherTimer? dismissTimer;
        private readonly Action<QuickAccessCardWindow> onRemoved;

        public SavedShot Shot { get; }

        public QuickAccessCardWindow(
            SavedShot shot,
            RockshotConfig.QuickAccessSection cfg,
            IQuickAccessActions actions,
            Action<QuickAccessCardWindow> onRemoved)
        {
            Shot = shot;
            this.onRemoved = onRemoved;

            Title = "Rockshot Quick Access";
            SystemDecorations = SystemDecorations.None;
            Topmost = true;
            CanResize = false;
            ShowInTaskbar = false;
            Width = 296;
            Height = 206;
            Background = Brushes.Transparent;
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

            thumb = new Image
            {
                Source = SkiaAvaloniaBridge.TryLoadBitmap(shot.Path),
                Height = 124,
                Stretch = Stretch.Uniform,
            };

            var toolbar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    UiKit.IconButton(Icons.Copy, L10n.T("qa.copy"), () => { actions.CopyShot(shot); Close(); }, size: 28),
                    UiKit.IconButton(Icons.PenLine, L10n.T("qa.edit"), () => { actions.AnnotateShot(shot); Close(); }, size: 28),
                    UiKit.IconButton(Icons.Pin, L10n.T("qa.pin"), () => { actions.PinShot(shot); Close(); }, size: 28),
                    UiKit.IconButton(Icons.Languages, L10n.T("qa.translate"), () => { actions.TranslateShot(shot); }, size: 28),
                    UiKit.IconButton(Icons.Cloud, "Cloud Share", () => { actions.ShareShot(shot); }, size: 28),
                    UiKit.IconButton(Icons.Folder, L10n.T("qa.showInFolder"), () => actions.OpenShotFolder(shot), size: 28),
                    UiKit.IconButton(Icons.Trash, L10n.T("qa.delete"), () => { actions.DeleteShot(shot); Close(); }, size: 28),
                    UiKit.IconButton(Icons.Close, L10n.T("qa.dismiss"), Close, size: 28),
                },
            };

            var info = new TextBlock
            {
                Text = $"{Path.GetFileName(shot.Path)} · {shot.Width}×{shot.Height}",
                FontSize = 11,
                Foreground = Palette.BTextMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            Content = new Border
            {
                Background = Palette.BCardBg,
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10),
                Child = new StackPanel
                {
                    Spacing = 7,
                    Children =
                    {
                        new Border
                        {
                            Background = Palette.BSidebarBg,
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(4),
                            Child = thumb,
                        },
                        info,
                        toolbar,
                    },
                },
            };

            if (cfg.AutoDismiss && cfg.AutoDismissDelay > 0)
            {
                dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(cfg.AutoDismissDelay) };
                dismissTimer.Tick += (_, _) => { dismissTimer.Stop(); Close(); };
                dismissTimer.Start();
                if (cfg.PauseCountdownOnHover)
                {
                    PointerEntered += (_, _) => dismissTimer.Stop();
                    PointerExited += (_, _) => dismissTimer.Start();
                }
            }

            Closed += (_, _) =>
            {
                dismissTimer?.Stop();
                SkiaAvaloniaBridge.ReplaceSource(thumb, null);
                onRemoved(this);
            };
        }

        public void ReloadThumbnail() => SkiaAvaloniaBridge.ReplaceSource(thumb, SkiaAvaloniaBridge.TryLoadBitmap(Shot.Path));
    }
}
