/**
 * [INPUT]: 依赖 Clipboard/ClipLibrary、Rockshot.Core.Clips、Theme/Palette & UiKit、Infrastructure/L10n & SkiaAvaloniaBridge
 * [OUTPUT]: ClipboardPanel（剪贴板与截图融合面板：侧栏分组、斜杠智能搜索、预览、12 种文本变换、AI/Markdown 复制、快捷键 Ctrl+1..9）
 * [POS]: Rockshot 核心资料库界面，统一浏览剪贴历史与截图/录屏历史。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Clips;

namespace Rockshot.App.Clipboard;

internal sealed class ClipboardPanel : Window
{
    private readonly ClipLibrary library;
    private readonly TextBox searchBox;
    private readonly StackPanel sidebarList;
    private readonly StackPanel feedList;
    private readonly StackPanel tagBar;
    private readonly Border previewHost;
    private readonly TextBlock statusText;
    private readonly WrapPanel slashBar;
    private readonly DispatcherTimer searchDebounceTimer;

    private FeedCategory currentCategory = FeedCategory.All;
    private string? activeTag;
    private List<FeedItem> items = [];
    private int selectedIndex = -1;
    private Bitmap? currentPreviewBitmap;

    public Action? OpenSettings { get; set; }
    public Action<FeedItem>? EnqueuePaste { get; set; }
    public Action<string>? Toast { get; set; }
    public Action<FeedItem>? TranslateItem { get; set; }
    public Action<string, FeedItem>? OpenEditor { get; set; }
    public Action<string>? ShareToCloud { get; set; }
    public Action<string>? ExcludeSourceApp { get; set; }
    public Func<bool>? PasteOnSelectProvider { get; set; }
    public Action<FeedItem>? OnItemCopied { get; set; }
    public Action<string>? CopyTransformedText { get; set; }

    public ClipboardPanel(ClipLibrary library)
    {
        this.library = library;
        Title = L10n.T("tray.openClipboard");
        Width = 980;
        Height = 640;
        MinWidth = 760;
        MinHeight = 480;
        Background = Palette.BWindowBg;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        searchDebounceTimer.Tick += (_, _) =>
        {
            searchDebounceTimer.Stop();
            selectedIndex = 0;
            RefreshList();
        };

        searchBox = new TextBox
        {
            Watermark = L10n.T("panel.searchHint"),
            Height = 34,
            CornerRadius = new CornerRadius(8),
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 13,
        };
        searchBox.TextChanged += (_, _) =>
        {
            searchDebounceTimer.Stop();
            searchDebounceTimer.Start();
        };

        slashBar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var token in new[] { "/shot", "/img", "/code", "/link", "/color", "/fav", "/today" })
        {
            var t = token;
            var chip = new Button
            {
                Content = new TextBlock { Text = t, FontSize = 11, Foreground = Palette.BTextMuted },
                Background = Palette.BChipBg,
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(99),
                Padding = new Thickness(8, 2),
                Margin = new Thickness(0, 0, 6, 4),
            };
            chip.Click += (_, _) =>
            {
                var cur = searchBox.Text ?? "";
                searchBox.Text = string.IsNullOrWhiteSpace(cur) ? t + " " : cur.TrimEnd() + " " + t + " ";
                searchBox.CaretIndex = searchBox.Text.Length;
            };
            slashBar.Children.Add(chip);
        }

        sidebarList = new StackPanel { Spacing = 2 };
        tagBar = new StackPanel { Spacing = 2, Margin = new Thickness(0, 10, 0, 0) };
        feedList = new StackPanel { Spacing = 4 };
        previewHost = new Border
        {
            Background = Palette.BCardBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14),
        };
        statusText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Palette.BTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var sidebar = new Border
        {
            Width = 186,
            Background = Palette.BSidebarBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(10, 12),
            Child = new ScrollViewer { Content = new StackPanel { Children = { sidebarList, tagBar } } },
        };

        var header = new Border
        {
            Padding = new Thickness(14, 12),
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new StackPanel
            {
                Children =
                {
                    new DockPanel { LastChildFill = true, Children = { MakeHeaderActions(), searchBox } },
                    slashBar,
                },
            },
        };

        var centerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("1.1*,1*"), Margin = new Thickness(12) };
        var listScroll = new ScrollViewer { Content = feedList, Margin = new Thickness(0, 0, 10, 0) };
        Grid.SetColumn(listScroll, 0);
        Grid.SetColumn(previewHost, 1);
        centerGrid.Children.Add(listScroll);
        centerGrid.Children.Add(previewHost);

        var footer = new Border
        {
            Padding = new Thickness(14, 8),
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = statusText,
        };

        var mainDock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        mainDock.Children.Add(header);
        mainDock.Children.Add(footer);
        mainDock.Children.Add(centerGrid);

        var root = new DockPanel();
        DockPanel.SetDock(sidebar, Dock.Left);
        root.Children.Add(sidebar);
        root.Children.Add(mainDock);
        Content = root;

        KeyDown += OnPanelKeyDown;
        Closing += (_, e) =>
        {
            searchDebounceTimer.Stop();
            if (AllowRealClose) return;
            e.Cancel = true;
            Hide();
        };
        Closed += (_, _) =>
        {
            searchDebounceTimer.Stop();
            previewHost.Child = null;
            currentPreviewBitmap?.Dispose();
            currentPreviewBitmap = null;
        };
        library.Changed += () => Dispatcher.UIThread.Post(RefreshAll);

        BuildSidebar();
        RefreshAll();
    }

    public bool AllowRealClose { get; set; }

    public void ShowPanel()
    {
        searchDebounceTimer.Stop();
        RefreshAll();
        Show();
        Activate();
        searchBox.Focus();
    }

    public void SetSearchForTest(string query)
    {
        searchBox.Text = query;
        searchDebounceTimer.Stop();
        selectedIndex = 0;
        RefreshList();
    }

    private void FlushPendingSearch()
    {
        if (!searchDebounceTimer.IsEnabled) return;
        searchDebounceTimer.Stop();
        selectedIndex = 0;
        RefreshList();
    }

    public int VisibleCount => items.Count;

    private Control MakeHeaderActions()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(panel, Dock.Right);
        panel.Children.Add(UiKit.IconButton(Icons.Settings, L10n.T("tray.settings"), () => OpenSettings?.Invoke(), size: 32));
        return panel;
    }

    private void BuildSidebar()
    {
        sidebarList.Children.Clear();
        AddGroupHeader(L10n.T("panel.group.library"));
        AddFilterButton(FeedCategory.All, L10n.T("panel.category.all"));
        AddFilterButton(FeedCategory.Favorites, L10n.T("panel.category.favorites"));
        AddFilterButton(FeedCategory.Captures, L10n.T("panel.category.captures"));

        AddGroupHeader(L10n.T("panel.group.content"));
        AddFilterButton(FeedCategory.Text, L10n.T("panel.category.text"));
        AddFilterButton(FeedCategory.Link, L10n.T("panel.category.link"));
        AddFilterButton(FeedCategory.Code, L10n.T("panel.category.code"));
        AddFilterButton(FeedCategory.Color, L10n.T("panel.category.color"));

        AddGroupHeader(L10n.T("panel.group.media"));
        AddFilterButton(FeedCategory.Image, L10n.T("panel.category.image"));
        AddFilterButton(FeedCategory.Video, L10n.T("panel.category.video"));
        AddFilterButton(FeedCategory.Audio, L10n.T("panel.category.audio"));

        AddGroupHeader(L10n.T("panel.group.files"));
        AddFilterButton(FeedCategory.File, L10n.T("panel.category.file"));
        AddFilterButton(FeedCategory.Pdf, L10n.T("panel.category.pdf"));
        AddFilterButton(FeedCategory.Document, L10n.T("panel.category.document"));
        AddFilterButton(FeedCategory.Spreadsheet, L10n.T("panel.category.spreadsheet"));
        AddFilterButton(FeedCategory.Archive, L10n.T("panel.category.archive"));
    }

    private void AddGroupHeader(string text)
    {
        sidebarList.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.BTextMuted,
            Margin = new Thickness(8, 10, 4, 4),
        });
    }

    private void AddFilterButton(FeedCategory category, string label)
    {
        var active = currentCategory == category && activeTag is null;
        var btn = new Button
        {
            Content = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = active ? Palette.BAccent : Palette.BText,
                FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Height = 30,
            Padding = new Thickness(10, 0),
            CornerRadius = new CornerRadius(7),
            Background = active ? Palette.BSelectedBg : Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        btn.Click += (_, _) =>
        {
            currentCategory = category;
            activeTag = null;
            BuildSidebar();
            RefreshList();
        };
        sidebarList.Children.Add(btn);
    }

    private void RefreshAll()
    {
        RebuildTags();
        RefreshList();
    }

    private void RebuildTags()
    {
        tagBar.Children.Clear();
        var tags = library.AllTags();
        if (tags.Count == 0) return;
        tagBar.Children.Add(new TextBlock
        {
            Text = L10n.T("panel.group.tags"),
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.BTextMuted,
            Margin = new Thickness(8, 6, 4, 4),
        });
        foreach (var tag in tags)
        {
            var t = tag;
            var active = string.Equals(activeTag, t, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Content = new TextBlock { Text = "#" + t, FontSize = 12, Foreground = active ? Palette.BAccent : Palette.BText },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Height = 28,
                Padding = new Thickness(10, 0),
                CornerRadius = new CornerRadius(6),
                Background = active ? Palette.BSelectedBg : Brushes.Transparent,
                BorderThickness = new Thickness(0),
            };
            btn.Click += (_, _) =>
            {
                activeTag = active ? null : t;
                RebuildTags();
                RefreshList();
            };
            tagBar.Children.Add(btn);
        }
    }

    private void RefreshList()
    {
        items = library.QueryFeed(currentCategory, searchBox.Text, activeTag).ToList();
        feedList.Children.Clear();

        if (items.Count == 0)
        {
            selectedIndex = -1;
            feedList.Children.Add(new TextBlock
            {
                Text = L10n.T("panel.empty"),
                FontSize = 13,
                Foreground = Palette.BTextMuted,
                Margin = new Thickness(12, 24),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            RenderPreview(null);
            statusText.Text = "0 items";
            return;
        }

        if (selectedIndex < 0 || selectedIndex >= items.Count) selectedIndex = 0;
        for (var i = 0; i < Math.Min(items.Count, 120); i++)
            feedList.Children.Add(BuildRow(items[i], i));

        RenderPreview(items[selectedIndex]);
        statusText.Text = $"{items.Count} items · Enter copy/paste · Ctrl+1..9 quick copy";
    }

    private void RenderSelectionOnly()
    {
        if (items.Count == 0) return;
        selectedIndex = Math.Clamp(selectedIndex, 0, items.Count - 1);
        for (var i = 0; i < feedList.Children.Count && i < items.Count; i++)
        {
            if (feedList.Children[i] is Button rowBtn)
            {
                var selected = i == selectedIndex;
                rowBtn.Background = selected ? Palette.BSelectedBg : Palette.BCardBg;
                rowBtn.BorderBrush = selected ? Palette.BAccent : Palette.BStroke;
            }
        }
        RenderPreview(items[selectedIndex]);
    }

    private Control BuildRow(FeedItem item, int index)
    {
        var selected = index == selectedIndex;
        var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Height = 52 };

        var badge = UiKit.Pill(index < 9 ? $"{index + 1}" : ClipLibrary.KindLabel(item));
        badge.Margin = new Thickness(0, 0, 8, 0);
        badge.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(badge, 0);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        textStack.Children.Add(new TextBlock
        {
            Text = item.Title,
            FontSize = 13,
            Foreground = Palette.BText,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        var meta = $"{ClipLibrary.KindLabel(item)} · {item.Date.LocalDateTime:MM-dd HH:mm}"
            + (string.IsNullOrEmpty(item.SourceAppName) ? "" : $" · {item.SourceAppName}");
        textStack.Children.Add(new TextBlock
        {
            Text = meta,
            FontSize = 11,
            Foreground = Palette.BTextMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        Grid.SetColumn(textStack, 1);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (item.Tags.Count > 0)
        {
            foreach (var tag in item.Tags.Take(2))
                right.Children.Add(UiKit.Pill("#" + tag, Palette.BSelectedBg, Palette.BAccent));
            if (item.Tags.Count > 2)
                right.Children.Add(UiKit.Pill($"+{item.Tags.Count - 2}"));
        }
        if (item.IsFavorite)
            right.Children.Add(Palette.Icon(Icons.Star, 13, Palette.BWarning));
        Grid.SetColumn(right, 2);

        rowGrid.Children.Add(badge);
        rowGrid.Children.Add(textStack);
        rowGrid.Children.Add(right);

        var btn = new Button
        {
            Content = rowGrid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(8),
            Background = selected ? Palette.BSelectedBg : Palette.BCardBg,
            BorderBrush = selected ? Palette.BAccent : Palette.BStroke,
            BorderThickness = new Thickness(1),
        };
        btn.Click += (_, _) => { selectedIndex = index; RenderSelectionOnly(); };
        btn.DoubleTapped += (_, _) => ActivateItem(item);
        return btn;
    }

    private void RenderPreview(FeedItem? item)
    {
        var previousBitmap = currentPreviewBitmap;
        currentPreviewBitmap = null;

        if (item is null)
        {
            previewHost.Child = new TextBlock
            {
                Text = L10n.T("panel.empty"),
                Foreground = Palette.BTextMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            previousBitmap?.Dispose();
            return;
        }

        var body = new StackPanel { Spacing = 10 };
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        void AddAction(Control c) { c.Margin = new Thickness(0, 0, 6, 6); actions.Children.Add(c); }

        AddAction(UiKit.ActionButton(L10n.T("panel.copy"), () => ActivateItem(item), primary: true, iconPath: Icons.Copy, height: 28));
        AddAction(UiKit.ActionButton(L10n.T("panel.favorite"), () => library.ToggleFavorite(item), iconPath: Icons.Star, height: 28));
        AddAction(UiKit.ActionButton(L10n.T("qa.translate"), () => TranslateItem?.Invoke(item), iconPath: Icons.Languages, height: 28));
        AddAction(UiKit.ActionButton("AI", () => { library.CopyItemForAi(item); Toast?.Invoke("Copied for AI"); }, iconPath: Icons.Feather, height: 28));
        AddAction(UiKit.ActionButton("MD", () => { library.CopyItemAsMarkdown(item); Toast?.Invoke("Copied Markdown"); }, height: 28));
        AddAction(UiKit.ActionButton("+ Stack", () => EnqueuePaste?.Invoke(item), height: 28));

        if (ClipLibrary.IsImageItem(item) && library.ResolveImagePath(item) is { } imgPath)
        {
            AddAction(UiKit.ActionButton(L10n.T("qa.edit"), () => OpenEditor?.Invoke(imgPath, item), iconPath: Icons.PenLine, height: 28));
            AddAction(UiKit.ActionButton("Cloud", () => ShareToCloud?.Invoke(imgPath), iconPath: Icons.Cloud, height: 28));
        }

        if (item is ClipFeedItem && !string.IsNullOrEmpty(item.SourceAppId))
            AddAction(UiKit.ActionButton($"Ignore {item.SourceAppId}", () => ExcludeSourceApp?.Invoke(item.SourceAppId), height: 28));

        AddAction(UiKit.IconButton(Icons.Trash, L10n.T("panel.delete"), () => library.Delete(item), size: 28));
        body.Children.Add(actions);

        if (ClipLibrary.IsImageItem(item) && library.ResolveImagePath(item) is { } path && SkiaAvaloniaBridge.TryLoadBitmap(path) is { } avBmp)
        {
            currentPreviewBitmap = avBmp;
            body.Children.Add(new Border
            {
                Background = Palette.BSidebarBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                Child = new Image { Source = avBmp, MaxHeight = 290, Stretch = Stretch.Uniform },
            });
        }
        else if (item is ClipFeedItem cf && cf.Record.Kind == ClipKind.Color && ClipColorParser.Parse(cf.Record.PlainText ?? "") is { } col)
        {
            byte r = (byte)Math.Clamp((int)Math.Round(col.R * 255), 0, 255);
            byte g = (byte)Math.Clamp((int)Math.Round(col.G * 255), 0, 255);
            byte b = (byte)Math.Clamp((int)Math.Round(col.B * 255), 0, 255);
            byte a = (byte)Math.Clamp((int)Math.Round(col.A * 255), 0, 255);
            body.Children.Add(new Border
            {
                Height = 96,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(a, r, g, b)),
                BorderBrush = Palette.BStroke,
                BorderThickness = new Thickness(1),
            });
            body.Children.Add(new TextBlock
            {
                Text = $"HEX: #{r:X2}{g:X2}{b:X2}   RGB: rgb({r}, {g}, {b})",
                FontSize = 13,
                Foreground = Palette.BText,
            });
        }
        else
        {
            var previewText = item is ClipFeedItem c ? (c.Record.PlainText ?? c.Record.Title) : item.Title;
            body.Children.Add(new TextBox
            {
                Text = previewText,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 260,
                FontSize = 12.5,
                Background = Palette.BSidebarBg,
            });

            if (item is ClipFeedItem textClip && !string.IsNullOrEmpty(textClip.Record.PlainText))
            {
                var txWrap = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (var kind in Enum.GetValues<ClipTextTransform>())
                {
                    var k = kind;
                    var b = new Button
                    {
                        Content = new TextBlock { Text = k.Title(), FontSize = 10.5, Foreground = Palette.BTextMuted },
                        Background = Palette.BChipBg,
                        BorderBrush = Palette.BStroke,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(6, 2),
                        Margin = new Thickness(0, 0, 4, 4),
                    };
                    b.Click += (_, _) =>
                    {
                        var transformed = k.Apply(textClip.Record.PlainText);
                        if (transformed is not null)
                        {
                            CopyTransformedText?.Invoke(transformed);
                            Toast?.Invoke($"{k.Title()}: {transformed[..Math.Min(40, transformed.Length)]}");
                        }
                    };
                    txWrap.Children.Add(b);
                }
                body.Children.Add(txWrap);
            }
        }

        if (item is ClipFeedItem oclip && !string.IsNullOrWhiteSpace(oclip.Record.OcrText))
        {
            body.Children.Add(new TextBlock { Text = "OCR", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Palette.BTextMuted });
            body.Children.Add(new TextBox
            {
                Text = oclip.Record.OcrText,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 110,
                FontSize = 12,
                Background = Palette.BSidebarBg,
            });
        }

        body.Children.Add(BuildTagEditorSection(item));

        previewHost.Child = new ScrollViewer { Content = body };
        previousBitmap?.Dispose();
    }

    private Control BuildTagEditorSection(FeedItem item)
    {
        var section = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        section.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Palette.Icon(Icons.Tag, 12, Palette.BTextMuted),
                new TextBlock
                {
                    Text = L10n.T("panel.tagsLabel"),
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Palette.BTextMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        });

        if (item.Tags.Count > 0)
        {
            var pillWrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var tag in item.Tags)
            {
                var t = tag;
                var chipBtn = new Button
                {
                    Content = new TextBlock { Text = $"#{t} ×", FontSize = 11, Foreground = Palette.BAccent },
                    Background = Palette.BSelectedBg,
                    BorderBrush = Palette.BStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(99),
                    Padding = new Thickness(8, 2),
                    Margin = new Thickness(0, 0, 5, 5),
                    Cursor = new Cursor(StandardCursorType.Hand),
                };
                chipBtn.Click += (_, _) =>
                {
                    var remaining = item.Tags.Where(x => !string.Equals(x, t, StringComparison.OrdinalIgnoreCase)).ToList();
                    library.SetTags(item, remaining);
                };
                pillWrap.Children.Add(chipBtn);
            }
            section.Children.Add(pillWrap);
        }

        var tagBox = new TextBox
        {
            Text = string.Join(", ", item.Tags),
            Watermark = L10n.T("panel.tagsHint"),
            Height = 30,
            FontSize = 12,
            CornerRadius = new CornerRadius(7),
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Palette.BSidebarBg,
        };

        void CommitTags()
        {
            var raw = (tagBox.Text ?? string.Empty)
                .Split([',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            library.SetTags(item, raw);
            Toast?.Invoke(L10n.T("panel.tagsSaved"));
        }

        tagBox.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Return)
            {
                CommitTags();
                e.Handled = true;
            }
        };

        var saveBtn = UiKit.ActionButton(L10n.T("panel.tagsSave"), CommitTags, height: 30);
        saveBtn.Cursor = new Cursor(StandardCursorType.Hand);
        saveBtn.Margin = new Thickness(6, 0, 0, 0);

        var row = new DockPanel();
        DockPanel.SetDock(saveBtn, Dock.Right);
        row.Children.Add(saveBtn);
        row.Children.Add(tagBox);
        section.Children.Add(row);

        return section;
    }

    private void ActivateItem(FeedItem item)
    {
        if (library.CopyItemToClipboard(item))
        {
            OnItemCopied?.Invoke(item);
            Hide();
        }
    }

    private void OnPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { searchDebounceTimer.Stop(); Hide(); e.Handled = true; return; }
        var focused = FocusManager?.GetFocusedElement();
        if (focused is TextBox && !ReferenceEquals(focused, searchBox)) return;

        FlushPendingSearch();

        if (e.Key == Key.Down && items.Count > 0)
        {
            selectedIndex = Math.Min(items.Count - 1, selectedIndex + 1);
            RenderSelectionOnly();
            e.Handled = true;
        }
        else if (e.Key == Key.Up && items.Count > 0)
        {
            selectedIndex = Math.Max(0, selectedIndex - 1);
            RenderSelectionOnly();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && selectedIndex >= 0 && selectedIndex < items.Count)
        {
            ActivateItem(items[selectedIndex]);
            e.Handled = true;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is >= Key.D1 and <= Key.D9)
        {
            var idx = e.Key - Key.D1;
            if (idx < items.Count) ActivateItem(items[idx]);
            e.Handled = true;
        }
    }
}
