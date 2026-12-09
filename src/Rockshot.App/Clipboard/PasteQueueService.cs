/**
 * [INPUT]: 依赖 Rockshot.Core.Clips.PasteQueue、Clipboard/ClipLibrary、Shell/AppServices、Theme/Palette & UiKit
 * [OUTPUT]: PasteQueueService（连续粘贴栈 FIFO/LIFO 管理、连续收集、浮动胶囊窗口）
 * [POS]: 连续收集与依次粘贴服务，使用 Core PasteQueue 状态机并由底部轻量胶囊控制消费。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.App.Theme;
using Rockshot.Core.Clips;

namespace Rockshot.App.Clipboard;

internal sealed class PasteQueueService : IPasteQueueOutput, IPasteKeyObserver
{
    private readonly ClipLibrary library;
    private readonly AppServices services;
    private readonly PasteQueue queue;
    private Window? capsule;
    private TextBlock? statusLabel;
    private Button? orderBtn;
    private Action? onPasteKey;
    private uint changeCount;

    public bool IsActive => queue.IsActive;
    public int Count => queue.Pending.Count;
    public uint ChangeCount => changeCount;

    public PasteQueueService(ClipLibrary library, AppServices services)
    {
        this.library = library;
        this.services = services;
        queue = new PasteQueue(this, this, services.Config.Clipboard.PasteQueueOrder);
        queue.Changed += () => Dispatcher.UIThread.Post(RefreshCapsule);
        services.ClipboardMonitor.CollectedItem += rec =>
            Dispatcher.UIThread.Post(() => Enqueue(new ClipFeedItem(rec)));
    }

    public bool Write(FeedItem item)
    {
        services.ClipboardMonitor.SuppressSelfWrite();
        var ok = library.CopyItemToClipboard(item);
        if (ok) changeCount++;
        return ok;
    }

    public void SendPaste() => services.ClipboardBackend.SendPaste();

    public void Start(Action onPasteKey) => this.onPasteKey = onPasteKey;
    public void Stop() => onPasteKey = null;

    public void StartCollecting()
    {
        services.ClipboardMonitor.CollectMode = true;
        queue.SetCollecting(true);
        EnsureCapsule();
        RefreshCapsule();
    }

    public void Enqueue(FeedItem item)
    {
        queue.Enqueue([item]);
        EnsureCapsule();
        RefreshCapsule();
    }

    public bool ConsumeNext()
    {
        if (queue.Next is not { } next) return false;
        Write(next);
        SendPaste();
        onPasteKey?.Invoke();
        if (!queue.IsActive) HideCapsule();
        return true;
    }

    public void Clear()
    {
        queue.Stop();
        services.ClipboardMonitor.CollectMode = false;
        HideCapsule();
    }

    public void ToggleOrder()
    {
        queue.ToggleOrder();
        services.Config.Clipboard.PasteQueueOrder = queue.Order;
        services.SaveConfig();
        RefreshCapsule();
    }

    private void EnsureCapsule()
    {
        if (capsule is not null)
        {
            if (!capsule.IsVisible) capsule.Show();
            return;
        }
        statusLabel = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            Foreground = Palette.BText,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 260,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        orderBtn = UiKit.ActionButton("FIFO", ToggleOrder, height: 26);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Palette.Icon(Icons.Copy, 14, Palette.BAccent),
                statusLabel,
                orderBtn,
                UiKit.ActionButton(L10n.T("panel.paste"), () => ConsumeNext(), primary: true, height: 26),
                UiKit.IconButton(Icons.Close, L10n.T("qa.dismiss"), Clear, size: 26),
            },
        };

        capsule = new Window
        {
            Title = "Rockshot Paste Stack",
            SystemDecorations = SystemDecorations.None,
            Topmost = true,
            CanResize = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            ShowInTaskbar = false,
            Content = new Border
            {
                Background = Palette.BCardBg,
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(99),
                Padding = new Thickness(14, 8),
                Child = row,
            },
        };
        capsule.Show();
    }

    private void RefreshCapsule()
    {
        if (statusLabel is null || orderBtn is null) return;
        var next = queue.Next;
        statusLabel.Text = next is not null
            ? $"{queue.Pending.Count} · {next.Title}"
            : (queue.IsCollecting ? "Collecting… Copy items to stack" : "Stack empty");
        orderBtn.Content = new TextBlock
        {
            Text = queue.Order == PasteQueueOrder.Fifo ? "FIFO" : "LIFO",
            FontSize = 11.5,
            Foreground = Palette.BText,
        };
    }

    private void HideCapsule() => capsule?.Hide();
}
