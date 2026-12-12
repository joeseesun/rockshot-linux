/**
 * [INPUT]: 依赖 Avalonia、Shell/AppServices、Translate/TranslationService & TranslationOAuthService、Updates/UpdateService、Rockshot.Core（Config/Translate）、Rockshot.Linux、Theme/Palette & UiKit
 * [OUTPUT]: SettingsWindow（7 页卡片式设置中心：常规、截图与录屏、快访与钉图、剪贴板与守卫、快捷键与 Wayland 绑定命令、翻译/AI/OAuth/云分享、高级与关于）
 * [POS]: 唯一单例偏好设置窗，修改即时写回 ~/.config/rockshot/config.toml。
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
using Rockshot.App.Translate;
using Rockshot.App.Updates;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Input;
using Rockshot.Core.Translate;
using Rockshot.Linux;

namespace Rockshot.App.Settings;

internal sealed class SettingsWindow : Window
{
    public static SettingsWindow? Instance { get; private set; }

    private readonly AppServices services;
    private readonly StackPanel navList = new() { Spacing = 4 };
    private readonly ScrollViewer pageHost = new();
    private string currentPage = "general";
    private Control? ocrSectionCard;

    private static readonly (string Id, string Title)[] Pages =
    [
        ("general", "General"),
        ("capture", "Capture & Recording"),
        ("quickAccess", "Quick Access & Pin"),
        ("clipboard", "Clipboard & Privacy"),
        ("shortcuts", "Shortcuts"),
        ("translate", "Translate, AI & Cloud"),
        ("about", "Advanced & About"),
    ];

    public SettingsWindow(AppServices services, string initialPage = "general")
    {
        this.services = services;
        Title = $"Rockshot {L10n.T("tray.settings")}";
        Width = 860;
        Height = 620;
        MinWidth = 720;
        MinHeight = 500;
        Background = Palette.BWindowBg;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var sidebar = new Border
        {
            Width = 200,
            Background = Palette.BSidebarBg,
            BorderBrush = Palette.BStroke,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(12, 14),
            Child = navList,
        };

        var root = new DockPanel();
        DockPanel.SetDock(sidebar, Dock.Left);
        root.Children.Add(sidebar);
        root.Children.Add(pageHost);
        Content = root;

        Closed += (_, _) => { if (Instance == this) Instance = null; };
        Navigate(initialPage);
    }

    public static void ShowSingle(AppServices services, string page = "general")
    {
        if (Instance is null)
        {
            Instance = new SettingsWindow(services, page);
            Instance.Show();
        }
        else
        {
            Instance.Navigate(page);
            Instance.Activate();
        }
    }

    public void Navigate(string page)
    {
        var scrollToOcr = string.Equals(page, "ocr", StringComparison.OrdinalIgnoreCase);
        currentPage = page switch
        {
            "ocr" or "capture" or "quickAccess" or "quick-access" or "clipboard" or "shortcuts" or "translate" or "advanced" or "about" =>
                page is "ocr" ? "capture" : page is "quick-access" ? "quickAccess" : page is "advanced" ? "about" : page,
            _ => "general",
        };
        ocrSectionCard = null;
        BuildNav();
        pageHost.Content = new Border
        {
            Padding = new Thickness(22, 18),
            Child = currentPage switch
            {
                "capture" => BuildCapturePage(),
                "quickAccess" => BuildQuickAccessPage(),
                "clipboard" => BuildClipboardPage(),
                "shortcuts" => BuildShortcutsPage(),
                "translate" => BuildTranslateAndCloudPage(),
                "about" => BuildAboutPage(),
                _ => BuildGeneralPage(),
            },
        };
        if (scrollToOcr && ocrSectionCard is { } target)
            Dispatcher.UIThread.Post(() => target.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void BuildNav()
    {
        navList.Children.Clear();
        navList.Children.Add(new TextBlock
        {
            Text = "Rockshot",
            FontSize = 16,
            FontWeight = FontWeight.Bold,
            Foreground = Palette.BText,
            Margin = new Thickness(8, 2, 0, 12),
        });
        foreach (var (id, title) in Pages)
        {
            var pid = id;
            var active = string.Equals(currentPage, id, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Content = new TextBlock
                {
                    Text = title,
                    FontSize = 13,
                    Foreground = active ? Palette.BAccent : Palette.BText,
                    FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
                },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Height = 34,
                Padding = new Thickness(12, 0),
                CornerRadius = new CornerRadius(8),
                Background = active ? Palette.BSelectedBg : Brushes.Transparent,
                BorderThickness = new Thickness(0),
            };
            btn.Click += (_, _) => Navigate(pid);
            navList.Children.Add(btn);
        }
    }

    private Control BuildGeneralPage()
    {
        var cfg = services.Config.General;
        var langBox = new ComboBox
        {
            ItemsSource = new[] { "system", "zh-Hans", "en" },
            SelectedItem = cfg.Language,
            Width = 180,
        };
        langBox.SelectionChanged += (_, _) =>
        {
            if (langBox.SelectedItem is string s) { cfg.Language = s; services.SaveConfig(); }
        };

        var soundChk = Check("Play shutter sound", cfg.PlaySounds, v => { cfg.PlaySounds = v; services.SaveConfig(); });
        var loginChk = Check("Start Rockshot at login (XDG Autostart)", cfg.StartAtLogin, v =>
        {
            cfg.StartAtLogin = v;
            LinuxSystemIntegration.SetAutostart(v);
            services.SaveConfig();
        });

        var exportBox = TextField(cfg.ExportLocation, v => { cfg.ExportLocation = v; services.SaveConfig(); });

        return PageStack("General",
            UiKit.Card(new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    Row("Language", langBox),
                    soundChk,
                    loginChk,
                    Row("Export Folder", exportBox),
                },
            }),
            UiKit.Card(new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = $"Desktop Environment: {services.Capabilities.SummaryLabel}", FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText },
                    new TextBlock { Text = $"Config: {services.Paths.ConfigFile}", FontSize = 11.5, Foreground = Palette.BTextMuted },
                    new TextBlock { Text = $"Data: {services.Paths.DataDir}", FontSize = 11.5, Foreground = Palette.BTextMuted },
                },
            }));
    }

    private Control BuildCapturePage()
    {
        var cap = services.Config.Capture;
        var after = services.Config.AfterCapture;
        var ocr = services.Config.Ocr;
        var rec = services.Config.Recording;

        var fmtBox = new ComboBox { ItemsSource = Enum.GetValues<ImageFormat>(), SelectedItem = cap.Format, Width = 140 };
        fmtBox.SelectionChanged += (_, _) => { if (fmtBox.SelectedItem is ImageFormat f) { cap.Format = f; services.SaveConfig(); } };

        var outBox = new ComboBox { ItemsSource = Enum.GetValues<RecordingOutput>(), SelectedItem = rec.Output, Width = 140 };
        outBox.SelectionChanged += (_, _) => { if (outBox.SelectedItem is RecordingOutput o) { rec.Output = o; services.SaveConfig(); } };

        var qualBox = new ComboBox { ItemsSource = Enum.GetValues<RecordingQuality>(), SelectedItem = rec.Quality, Width = 140 };
        qualBox.SelectionChanged += (_, _) => { if (qualBox.SelectedItem is RecordingQuality q) { rec.Quality = q; services.SaveConfig(); } };

        var ocrAfterItems = new[]
        {
            L10n.T("settings.ocr.afterAction.copy"),
            L10n.T("settings.ocr.afterAction.window"),
        };
        var ocrAfterBox = new ComboBox
        {
            ItemsSource = ocrAfterItems,
            SelectedIndex = ocr.AfterAction == OcrAfterAction.Window ? 1 : 0,
            Width = 220,
        };
        var ocrAutoCopyChk = Check(L10n.T("settings.ocr.windowAutoCopy"), ocr.WindowAutoCopy, v => { ocr.WindowAutoCopy = v; services.SaveConfig(); });
        var ocrAutoCopyHint = new TextBlock
        {
            Text = L10n.T("settings.ocr.windowAutoCopyHint"),
            FontSize = 11.5,
            Foreground = Palette.BTextMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24, -4, 0, 0),
        };
        void SyncOcrAutoCopyState()
        {
            var isWindow = ocr.AfterAction == OcrAfterAction.Window;
            ocrAutoCopyChk.IsEnabled = isWindow;
            ocrAutoCopyChk.Opacity = isWindow ? 1.0 : 0.45;
            ocrAutoCopyHint.Opacity = isWindow ? 1.0 : 0.45;
        }
        SyncOcrAutoCopyState();
        ocrAfterBox.SelectionChanged += (_, _) =>
        {
            ocr.AfterAction = ocrAfterBox.SelectedIndex == 1 ? OcrAfterAction.Window : OcrAfterAction.Copy;
            SyncOcrAutoCopyState();
            services.SaveConfig();
        };

        ocrSectionCard = UiKit.Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = L10n.T("settings.ocr"), FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText },
                Row(L10n.T("settings.ocr.afterAction"), ocrAfterBox),
                new TextBlock
                {
                    Text = L10n.T("settings.ocr.afterActionHint"),
                    FontSize = 11.5,
                    Foreground = Palette.BTextMuted,
                    TextWrapping = TextWrapping.Wrap,
                },
                ocrAutoCopyChk,
                ocrAutoCopyHint,
            },
        });

        return PageStack("Capture & Recording",
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Row("Image Format", fmtBox),
                    Row("Filename Template", TextField(cap.ScreenshotTemplate, v => { cap.ScreenshotTemplate = v; services.SaveConfig(); })),
                    Check("Show cursor in screenshots", cap.ShowCursor, v => { cap.ShowCursor = v; services.SaveConfig(); }),
                    Check("Show 8× pixel magnifier by default", cap.ShowMagnifier, v => { cap.ShowMagnifier = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.showShortcutTips"), cap.ShowShortcutTips, v => { cap.ShowShortcutTips = v; services.SaveConfig(); }),
                    Check("Save file after capture", after.Save, v => { after.Save = v; services.SaveConfig(); }),
                    Check("Copy image to clipboard", after.CopyFile, v => { after.CopyFile = v; services.SaveConfig(); }),
                    Check("Show Quick Access card", after.QuickAccess, v => { after.QuickAccess = v; services.SaveConfig(); }),
                    Check("Open Annotate automatically", after.OpenAnnotate, v => { after.OpenAnnotate = v; services.SaveConfig(); }),
                },
            }),
            ocrSectionCard,
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Screen Recording (FFmpeg / PipeWire / GIF)", FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText },
                    Row("Output Mode", outBox),
                    Row("Quality", qualBox),
                    Check("Record system audio (PipeWire/PulseAudio monitor)", rec.SystemAudio, v => { rec.SystemAudio = v; services.SaveConfig(); }),
                    Check("Record microphone (+ 5s muted guard)", rec.Microphone, v => { rec.Microphone = v; services.SaveConfig(); }),
                    Check("Show cursor while recording", rec.ShowCursor, v => { rec.ShowCursor = v; services.SaveConfig(); }),
                },
            }));
    }

    private Control BuildQuickAccessPage()
    {
        var qa = services.Config.QuickAccess;
        var posBox = new ComboBox { ItemsSource = Enum.GetValues<QuickAccessPosition>(), SelectedItem = qa.Position, Width = 180 };
        posBox.SelectionChanged += (_, _) => { if (posBox.SelectedItem is QuickAccessPosition p) { qa.Position = p; services.SaveConfig(); } };

        return PageStack("Quick Access & Pin",
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Check("Enable Quick Access floating cards", qa.Enabled, v => { qa.Enabled = v; services.SaveConfig(); }),
                    Row("Corner Position", posBox),
                    Check("Auto-dismiss after delay", qa.AutoDismiss, v => { qa.AutoDismiss = v; services.SaveConfig(); }),
                    Check("Pause auto-dismiss on hover", qa.PauseCountdownOnHover, v => { qa.PauseCountdownOnHover = v; services.SaveConfig(); }),
                    Check("Enable gradient beautify border on Pin windows", qa.PinBeautifyEnabled, v => { qa.PinBeautifyEnabled = v; services.SaveConfig(); }),
                },
            }));
    }

    private Control BuildClipboardPage()
    {
        var cb = services.Config.Clipboard;
        var modeBox = new ComboBox { ItemsSource = Enum.GetValues<ClipboardCaptureMode>(), SelectedItem = cb.CaptureMode, Width = 160 };
        modeBox.SelectionChanged += (_, _) => { if (modeBox.SelectedItem is ClipboardCaptureMode m) { cb.CaptureMode = m; services.SaveConfig(); } };

        var queueBox = new ComboBox { ItemsSource = Enum.GetValues<PasteQueueOrder>(), SelectedItem = cb.PasteQueueOrder, Width = 160 };
        queueBox.SelectionChanged += (_, _) => { if (queueBox.SelectedItem is PasteQueueOrder o) { cb.PasteQueueOrder = o; services.SaveConfig(); } };

        return PageStack("Clipboard & Privacy Guard",
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Check("Enable Clipboard Library", cb.Enabled, v => { cb.Enabled = v; services.SaveConfig(); }),
                    Row("Capture Mode", modeBox),
                    Row("Paste Stack Order", queueBox),
                    Check("Capture text, links, code, and colors", cb.CaptureText, v => { cb.CaptureText = v; services.SaveConfig(); }),
                    Check("Capture external images", cb.CaptureImages, v => { cb.CaptureImages = v; services.SaveConfig(); }),
                    Check("Capture file paths", cb.CaptureFiles, v => { cb.CaptureFiles = v; services.SaveConfig(); }),
                    Check("Strip companion bitmaps from rich text", cb.StripCompanionImages, v => { cb.StripCompanionImages = v; services.SaveConfig(); }),
                    Check("Background OCR indexing for images", cb.RecognizeImageText, v => { cb.RecognizeImageText = v; services.SaveConfig(); }),
                    Check("Include screenshots in clipboard feed", cb.IncludeCaptures, v => { cb.IncludeCaptures = v; services.SaveConfig(); }),
                    Row("Excluded Apps (comma-separated)", TextField(string.Join(", ", cb.ExcludedApps), v =>
                    {
                        cb.ExcludedApps = v.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => s.ToLowerInvariant()).Distinct().ToList();
                        services.SaveConfig();
                    })),
                },
            }));
    }

    private Control BuildShortcutsPage()
    {
        var list = new StackPanel { Spacing = 8 };
        if (!services.Capabilities.GlobalHotkeysNative)
        {
            list.Children.Add(UiKit.Card(new TextBlock
            {
                Text = "Wayland session detected: bind these CLI commands in GNOME / KDE / Hyprland keyboard settings for zero-latency global triggers.",
                FontSize = 12,
                Foreground = Palette.BWarning,
                TextWrapping = TextWrapping.Wrap,
            }));
        }

        foreach (var act in Enum.GetValues<ShortcutAction>())
        {
            var a = act;
            var cur = services.Config.Shortcuts.GetValueOrDefault(a, a.Default());
            var box = new TextBox { Text = cur, Watermark = L10n.T("settings.unbound"), Width = 170 };
            Button? clearBtn = null;
            void ApplyShortcut(string txt)
            {
                services.Config.Shortcuts[a] = txt;
                services.SaveConfig();
                services.Hotkeys.Apply(services.Config.Shortcuts);
                if (clearBtn is not null)
                {
                    clearBtn.IsEnabled = txt.Length > 0;
                    clearBtn.Opacity = txt.Length > 0 ? 1.0 : 0.3;
                }
            }
            box.LostFocus += (_, _) =>
            {
                var txt = (box.Text ?? "").Trim();
                if (txt.Length == 0 || HotkeyGesture.Parse(txt) is not null)
                    ApplyShortcut(txt);
            };
            clearBtn = UiKit.ActionButton("×", () =>
            {
                box.Text = "";
                ApplyShortcut("");
            }, height: 28);
            clearBtn.Width = 28;
            clearBtn.IsEnabled = cur.Length > 0;
            clearBtn.Opacity = cur.Length > 0 ? 1.0 : 0.3;
            var cliCmd = LinuxSystemIntegration.CliCommandFor(a);
            var copyCli = UiKit.ActionButton("Copy CLI", () => services.ClipboardBackend.WriteText(cliCmd), height: 28);
            var row = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { box, clearBtn, copyCli } };
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            row.Children.Add(new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = a.ToString(), FontSize = 13, Foreground = Palette.BText },
                    new TextBlock { Text = cliCmd, FontSize = 11, Foreground = Palette.BTextMuted },
                },
            });
            list.Children.Add(row);
        }

        return PageStack("Shortcuts", UiKit.Card(list));
    }

    private Control BuildTranslateAndCloudPage()
    {
        var tr = services.Config.Translate;
        var cl = services.Config.Cloud;
        var probeResult = new TextBlock { Text = "Click Probe to scan local Magpie / Ollama / LM Studio / MLX / vLLM", FontSize = 11.5, Foreground = Palette.BTextMuted, TextWrapping = TextWrapping.Wrap };

        var engineBox = new ComboBox
        {
            ItemsSource = new[] { "free:google", "free:bilibili", "endpoint" },
            SelectedItem = tr.SelectedEngine,
            Width = 180,
        };
        engineBox.SelectionChanged += (_, _) =>
        {
            if (engineBox.SelectedItem is string s)
            {
                tr.SelectedEngine = s;
                if (!tr.EnabledEngines.Contains(s, StringComparer.OrdinalIgnoreCase))
                    tr.EnabledEngines.Add(s);
                services.SaveConfig();
            }
        };

        var baseUrlBox = TextField(tr.EndpointBaseUrl, v => { tr.EndpointBaseUrl = v; services.SaveConfig(); });
        var modelBox = TextField(tr.EndpointModel, v => { tr.EndpointModel = v; services.SaveConfig(); });
        var apiKeyBox = new TextBox { PasswordChar = '•', Watermark = "API Key (stored in Linux Secret Service)", Text = TranslationService.ApiKey ?? "", Width = 280 };
        apiKeyBox.LostFocus += (_, _) => TranslationService.ApiKey = apiKeyBox.Text;

        var probeBtn = UiKit.ActionButton("Probe Local AI", async () =>
        {
            probeResult.Text = "Probing 127.0.0.1 services...";
            var found = new List<string>();
            foreach (var p in TranslationProviderCatalog.All.Where(x => x.IsLocal))
            {
                var (alive, models) = await TranslationService.ProbeLocalServerAsync(p.BaseUrl);
                if (alive) found.Add($"● {p.DisplayName(false)} ({models.Count} models)");
            }
            probeResult.Text = found.Count > 0 ? string.Join("  ·  ", found) : "No local AI server detected on default ports.";
        }, iconPath: Icons.Cpu, height: 28);

        var oauthRow = new WrapPanel();
        void AddOAuth(string label, TranslationOAuthFlow flow)
        {
            var b = UiKit.ActionButton(label, async () =>
            {
                try
                {
                    probeResult.Text = $"Opening browser for {label}...";
                    var done = await TranslationOAuthService.SignInWithBrowserAsync(flow);
                    if (done.IsSuccess && !string.IsNullOrEmpty(done.StoredValue))
                    {
                        TranslationService.ApiKey = done.StoredValue;
                        tr.SelectedEngine = "endpoint";
                        services.SaveConfig();
                        probeResult.Text = $"{label} connected!";
                    }
                }
                catch (Exception ex) { probeResult.Text = $"{label} failed: {ex.Message}"; }
            }, height: 26);
            b.Margin = new Thickness(0, 0, 6, 6);
            oauthRow.Children.Add(b);
        }
        AddOAuth("TokenDance OAuth", TranslationOAuthFlow.TokenDance);
        AddOAuth("OpenRouter OAuth", TranslationOAuthFlow.OpenRouter);
        AddOAuth("Codex OAuth", TranslationOAuthFlow.CodexAccount);
        AddOAuth("ChatGPT OAuth", TranslationOAuthFlow.ChatGptAccount);

        var cloudProviderBox = new ComboBox
        {
            ItemsSource = new[] { "none", "s3", "webdav", "imgbb", "custom" },
            SelectedItem = cl.Provider,
            Width = 160,
        };
        cloudProviderBox.SelectionChanged += (_, _) => { if (cloudProviderBox.SelectedItem is string s) { cl.Provider = s; services.SaveConfig(); } };

        var cloudSecretBox = new TextBox { PasswordChar = '•', Watermark = "Secret Access Key / Token / Password", Text = services.Secrets.Get(CloudShareService.SecretSlot) ?? "", Width = 280 };
        cloudSecretBox.LostFocus += (_, _) => services.Secrets.Set(CloudShareService.SecretSlot, cloudSecretBox.Text);

        return PageStack("Translate, AI Providers & Cloud Share",
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Bob-Style Translation & AI Models", FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText },
                    Row("Primary Engine", engineBox),
                    Row("Custom Base URL", baseUrlBox),
                    Row("Model ID", modelBox),
                    Row("API Key / OAuth", apiKeyBox),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { probeBtn } },
                    oauthRow,
                    probeResult,
                },
            }),
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Cloud Share (S3 / Cloudflare R2 / WebDAV / Imgbb / Custom HTTP)", FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText },
                    Row("Provider", cloudProviderBox),
                    Row("S3 Endpoint", TextField(cl.Endpoint, v => { cl.Endpoint = v; services.SaveConfig(); })),
                    Row("Bucket", TextField(cl.Bucket, v => { cl.Bucket = v; services.SaveConfig(); })),
                    Row("Access Key ID", TextField(cl.AccessKeyId, v => { cl.AccessKeyId = v; services.SaveConfig(); })),
                    Row("Public Base URL", TextField(cl.PublicBaseUrl, v => { cl.PublicBaseUrl = v; services.SaveConfig(); })),
                    Row("WebDAV URL", TextField(cl.WebDavUrl, v => { cl.WebDavUrl = v; services.SaveConfig(); })),
                    Row("Secret / Token", cloudSecretBox),
                },
            }));
    }

    private Control BuildAboutPage()
    {
        var updateLabel = new TextBlock { Text = $"Version {AppInfo.Version}", FontSize = 13, Foreground = Palette.BText };
        return PageStack("Advanced & About",
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Rockshot for Linux", FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Palette.BText },
                    updateLabel,
                    new TextBlock { Text = "Unified screenshot, annotation, OCR, Bob-style translation, and clipboard library.", FontSize = 12.5, Foreground = Palette.BTextMuted },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children =
                        {
                            UiKit.ActionButton("Check for Updates", async () =>
                            {
                                updateLabel.Text = "Checking GitHub Releases...";
                                var rel = await UpdateService.CheckLatestAsync();
                                updateLabel.Text = rel is null ? $"Version {AppInfo.Version} (offline)" : rel.HasUpdate ? $"Update available: {rel.Tag}" : $"Up to date ({AppInfo.Version})";
                            }, primary: true, iconPath: Icons.RefreshCw, height: 30),
                            UiKit.ActionButton("Register rockshot://", () => LinuxSystemIntegration.EnsureUrlProtocol(), height: 30),
                            UiKit.ActionButton("Open Data Folder", () => LinuxSystemIntegration.OpenFolder(services.Paths.DataDir), iconPath: Icons.Folder, height: 30),
                        },
                    },
                },
            }));
    }

    private static StackPanel PageStack(string heading, params Control[] cards)
    {
        var sp = new StackPanel { Spacing = 14 };
        sp.Children.Add(new TextBlock { Text = heading, FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Palette.BText });
        foreach (var c in cards) sp.Children.Add(c);
        return sp;
    }

    private static Control Row(string label, Control field)
    {
        var dock = new DockPanel();
        DockPanel.SetDock(field, Dock.Right);
        dock.Children.Add(field);
        dock.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Foreground = Palette.BText, VerticalAlignment = VerticalAlignment.Center });
        return dock;
    }

    private static CheckBox Check(string label, bool value, Action<bool> onChanged)
    {
        var c = new CheckBox { Content = label, IsChecked = value };
        c.IsCheckedChanged += (_, _) => onChanged(c.IsChecked == true);
        return c;
    }

    private static TextBox TextField(string initial, Action<string> onCommit)
    {
        var tb = new TextBox { Text = initial, Width = 280 };
        tb.LostFocus += (_, _) => onCommit(tb.Text ?? "");
        return tb;
    }
}
