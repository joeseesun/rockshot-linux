/**
 * [INPUT]: 依赖 Avalonia、Shell/AppServices、Infrastructure/L10n、Translate/TranslationService & TranslationOAuthService、Updates/UpdateService、Rockshot.Core（Config/Translate）、Rockshot.Linux、Theme/Palette & UiKit
 * [OUTPUT]: SettingsWindow（7 页全双语卡片式设置中心：通用、截图与录屏、快速访问与贴图、剪贴板与隐私、快捷键与 Wayland 绑定命令、翻译/AI/OAuth/云分享、高级与关于；切换语言即时刷新）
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

    private static readonly (string Id, string TitleKey)[] Pages =
    [
        ("general", "settings.page.general"),
        ("capture", "settings.page.captureRecording"),
        ("quickAccess", "settings.page.quickAccessPin"),
        ("clipboard", "settings.page.clipboardPrivacy"),
        ("shortcuts", "settings.page.shortcuts"),
        ("translate", "settings.page.translateCloud"),
        ("about", "settings.page.advancedAbout"),
    ];

    public SettingsWindow(AppServices services, string initialPage = "general")
    {
        this.services = services;
        Title = L10n.T("settings.title");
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

    public void RefreshLocale()
    {
        Title = L10n.T("settings.title");
        Navigate(currentPage);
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
        Title = L10n.T("settings.title");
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
        foreach (var (id, titleKey) in Pages)
        {
            var pid = id;
            var active = string.Equals(currentPage, id, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Content = new TextBlock
                {
                    Text = L10n.T(titleKey),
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
        var langBox = LocalizedCombo(
            cfg.Language,
            [
                ("system", L10n.T("settings.language.system")),
                ("zh-Hans", L10n.T("settings.language.zhHans")),
                ("en", L10n.T("settings.language.en")),
            ],
            v =>
            {
                if (string.Equals(cfg.Language, v, StringComparison.Ordinal)) return;
                cfg.Language = v;
                services.SaveConfig();
                Dispatcher.UIThread.Post(RefreshLocale);
            },
            width: 180);

        var langHint = new TextBlock
        {
            Text = L10n.T("settings.languageImmediateHint"),
            FontSize = 11.5,
            Foreground = Palette.BTextMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, -4, 0, 0),
        };

        var soundChk = Check(L10n.T("settings.playSounds"), cfg.PlaySounds, v => { cfg.PlaySounds = v; services.SaveConfig(); });
        var loginChk = Check(L10n.T("settings.startAtLoginLinux"), cfg.StartAtLogin, v =>
        {
            cfg.StartAtLogin = v;
            LinuxSystemIntegration.SetAutostart(v);
            services.SaveConfig();
        });

        var exportBox = TextField(cfg.ExportLocation, v => { cfg.ExportLocation = v; services.SaveConfig(); });

        return PageStack(L10n.T("settings.page.general"),
            UiKit.Card(new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    Row(L10n.T("settings.language"), langBox),
                    langHint,
                    soundChk,
                    loginChk,
                    Row(L10n.T("settings.exportLocation"), exportBox),
                },
            }),
            UiKit.Card(new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = string.Format(L10n.T("settings.general.desktopEnv"), services.Capabilities.SummaryLabel), FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText },
                    new TextBlock { Text = string.Format(L10n.T("settings.general.configPath"), services.Paths.ConfigFile), FontSize = 11.5, Foreground = Palette.BTextMuted },
                    new TextBlock { Text = string.Format(L10n.T("settings.general.dataPath"), services.Paths.DataDir), FontSize = 11.5, Foreground = Palette.BTextMuted },
                },
            }));
    }

    private Control BuildCapturePage()
    {
        var cap = services.Config.Capture;
        var after = services.Config.AfterCapture;
        var ocr = services.Config.Ocr;
        var rec = services.Config.Recording;

        var fmtBox = LocalizedCombo(
            cap.Format,
            [
                (ImageFormat.Png, "PNG"),
                (ImageFormat.Jpeg, "JPEG"),
                (ImageFormat.Webp, "WebP"),
            ],
            f => { cap.Format = f; services.SaveConfig(); },
            width: 140);

        var outBox = LocalizedCombo(
            rec.Output,
            [
                (RecordingOutput.Video, L10n.T("settings.rec.outputVideo")),
                (RecordingOutput.Gif, L10n.T("settings.rec.outputGif")),
            ],
            o => { rec.Output = o; services.SaveConfig(); },
            width: 160);

        var qualBox = LocalizedCombo(
            rec.Quality,
            [
                (RecordingQuality.High, L10n.T("settings.rec.high")),
                (RecordingQuality.Medium, L10n.T("settings.rec.medium")),
                (RecordingQuality.Low, L10n.T("settings.rec.low")),
            ],
            q => { rec.Quality = q; services.SaveConfig(); },
            width: 160);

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

        var ocrAfterBox = LocalizedCombo(
            ocr.AfterAction,
            [
                (OcrAfterAction.Copy, L10n.T("settings.ocr.afterAction.copy")),
                (OcrAfterAction.Window, L10n.T("settings.ocr.afterAction.window")),
            ],
            action =>
            {
                ocr.AfterAction = action;
                SyncOcrAutoCopyState();
                services.SaveConfig();
            },
            width: 220);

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

        return PageStack(L10n.T("settings.page.captureRecording"),
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Row(L10n.T("settings.format"), fmtBox),
                    Row(L10n.T("settings.namingTemplate"), TextField(cap.ScreenshotTemplate, v => { cap.ScreenshotTemplate = v; services.SaveConfig(); })),
                    Check(L10n.T("settings.showCursor"), cap.ShowCursor, v => { cap.ShowCursor = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.includeRockshot"), cap.IncludeRockshotInScreenshots, v => { cap.IncludeRockshotInScreenshots = v; services.SaveConfig(); }),
                    new TextBlock { Text = L10n.T("settings.includeRockshotHint"), FontSize = 11.5, Foreground = Palette.BTextMuted, TextWrapping = TextWrapping.Wrap },
                    Check(L10n.T("settings.showMagnifier"), cap.ShowMagnifier, v => { cap.ShowMagnifier = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.showShortcutTips"), cap.ShowShortcutTips, v => { cap.ShowShortcutTips = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.after.save"), after.Save, v => { after.Save = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.after.copy"), after.CopyFile, v => { after.CopyFile = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.after.quickAccess"), after.QuickAccess, v => { after.QuickAccess = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.after.annotate"), after.OpenAnnotate, v => { after.OpenAnnotate = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.annotate.scrollWheel"), services.Config.Annotate.ScrollWheelAdjustEnabled, v => { services.Config.Annotate.ScrollWheelAdjustEnabled = v; services.SaveConfig(); }),
                    new TextBlock { Text = L10n.T("settings.annotate.scrollWheelHint"), FontSize = 11.5, Foreground = Palette.BTextMuted, TextWrapping = TextWrapping.Wrap },
                },
            }),
            ocrSectionCard,
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = L10n.T("settings.rec.linuxHeader"), FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText },
                    Row(L10n.T("settings.rec.output"), outBox),
                    Row(L10n.T("settings.rec.quality"), qualBox),
                    Check(L10n.T("settings.rec.systemAudioLinux"), rec.SystemAudio, v => { rec.SystemAudio = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.rec.microphoneLinux"), rec.Microphone, v => { rec.Microphone = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.rec.showCursor"), rec.ShowCursor, v => { rec.ShowCursor = v; services.SaveConfig(); }),
                },
            }));
    }

    private Control BuildQuickAccessPage()
    {
        var qa = services.Config.QuickAccess;
        var posBox = LocalizedCombo(
            qa.Position,
            [
                (QuickAccessPosition.TopLeading, L10n.T("settings.qa.topLeft")),
                (QuickAccessPosition.TopTrailing, L10n.T("settings.qa.topRight")),
                (QuickAccessPosition.BottomLeading, L10n.T("settings.qa.bottomLeft")),
                (QuickAccessPosition.BottomTrailing, L10n.T("settings.qa.bottomRight")),
            ],
            p => { qa.Position = p; services.SaveConfig(); },
            width: 180);

        return PageStack(L10n.T("settings.page.quickAccessPin"),
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Check(L10n.T("settings.qa.enabled"), qa.Enabled, v => { qa.Enabled = v; services.SaveConfig(); }),
                    Row(L10n.T("settings.qa.position"), posBox),
                    Check(L10n.T("settings.qa.autoDismiss"), qa.AutoDismiss, v => { qa.AutoDismiss = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.qa.pauseOnHover"), qa.PauseCountdownOnHover, v => { qa.PauseCountdownOnHover = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.qa.pinBeautify"), qa.PinBeautifyEnabled, v => { qa.PinBeautifyEnabled = v; services.SaveConfig(); }),
                },
            }));
    }

    private Control BuildClipboardPage()
    {
        var cb = services.Config.Clipboard;
        var modeBox = LocalizedCombo(
            cb.CaptureMode,
            [
                (ClipboardCaptureMode.All, L10n.T("settings.clip.modeAll")),
                (ClipboardCaptureMode.Light, L10n.T("settings.clip.modeLight")),
                (ClipboardCaptureMode.CollectOnly, L10n.T("settings.clip.modeCollectOnly")),
            ],
            m => { cb.CaptureMode = m; services.SaveConfig(); },
            width: 240);

        var queueBox = LocalizedCombo(
            cb.PasteQueueOrder,
            [
                (PasteQueueOrder.Fifo, L10n.T("settings.clip.queueFifo")),
                (PasteQueueOrder.Lifo, L10n.T("settings.clip.queueLifo")),
            ],
            o => { cb.PasteQueueOrder = o; services.SaveConfig(); },
            width: 240);

        return PageStack(L10n.T("settings.page.clipboardPrivacy"),
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Check(L10n.T("settings.clip.enabled"), cb.Enabled, v => { cb.Enabled = v; services.SaveConfig(); }),
                    Row(L10n.T("settings.clip.mode"), modeBox),
                    Row(L10n.T("settings.clip.pasteQueueOrder"), queueBox),
                    Check(L10n.T("settings.clip.captureText"), cb.CaptureText, v => { cb.CaptureText = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.clip.captureImages"), cb.CaptureImages, v => { cb.CaptureImages = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.clip.captureFiles"), cb.CaptureFiles, v => { cb.CaptureFiles = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.clip.stripCompanion"), cb.StripCompanionImages, v => { cb.StripCompanionImages = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.clip.ocr"), cb.RecognizeImageText, v => { cb.RecognizeImageText = v; services.SaveConfig(); }),
                    Check(L10n.T("settings.clip.includeCaptures"), cb.IncludeCaptures, v => { cb.IncludeCaptures = v; services.SaveConfig(); }),
                    Row(L10n.T("settings.clip.excludedAppsLinux"), TextField(string.Join(", ", cb.ExcludedApps), v =>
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
                Text = L10n.T("settings.shortcuts.waylandHint"),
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
            var copyLabel = L10n.T("settings.shortcuts.copyCli");
            Button? copyCli = null;
            copyCli = UiKit.ActionButton(copyLabel, async () =>
            {
                services.ClipboardBackend.WriteText(cliCmd);
                if (copyCli is not null)
                {
                    SetButtonLabel(copyCli, L10n.T("settings.shortcuts.copiedCli"));
                    await Task.Delay(1200);
                    SetButtonLabel(copyCli, copyLabel);
                }
            }, height: 28);
            var row = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { box, clearBtn, copyCli } };
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            row.Children.Add(new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = L10n.T($"shortcut.{a.Key()}"), FontSize = 13, Foreground = Palette.BText },
                    new TextBlock { Text = cliCmd, FontSize = 11, Foreground = Palette.BTextMuted },
                },
            });
            list.Children.Add(row);
        }

        return PageStack(L10n.T("settings.page.shortcuts"), UiKit.Card(list));
    }

    private Control BuildTranslateAndCloudPage()
    {
        var tr = services.Config.Translate;
        var cl = services.Config.Cloud;
        var probeResult = new TextBlock { Text = L10n.T("settings.tr.probeHint"), FontSize = 11.5, Foreground = Palette.BTextMuted, TextWrapping = TextWrapping.Wrap };

        var engineBox = LocalizedCombo(
            tr.SelectedEngine,
            [
                ("free:google", L10n.T("translate.engine.google")),
                ("free:bilibili", L10n.T("translate.engine.bilibili")),
                ("endpoint", L10n.T("translate.engine.endpoint")),
            ],
            s =>
            {
                tr.SelectedEngine = s;
                if (!tr.EnabledEngines.Contains(s, StringComparer.OrdinalIgnoreCase))
                    tr.EnabledEngines.Add(s);
                services.SaveConfig();
            },
            width: 220);

        var baseUrlBox = TextField(tr.EndpointBaseUrl, v => { tr.EndpointBaseUrl = v; services.SaveConfig(); });
        var modelBox = TextField(tr.EndpointModel, v => { tr.EndpointModel = v; services.SaveConfig(); });
        var initialApiKey = TranslationService.TryGetCachedApiKey(out var cachedApiKey) ? (cachedApiKey ?? "") : "";
        var apiKeyEdited = false;
        var apiKeyBox = new TextBox { PasswordChar = '•', Watermark = L10n.T("settings.tr.apiKeyLinuxHint"), Text = initialApiKey, Width = 280 };
        apiKeyBox.KeyDown += (_, _) => apiKeyEdited = true;
        apiKeyBox.LostFocus += (_, _) =>
        {
            apiKeyEdited = true;
            var val = apiKeyBox.Text;
            _ = TranslationService.SetApiKeyAsync(val);
        };

        var probeBtn = UiKit.ActionButton(L10n.T("settings.tr.probeButton"), async () =>
        {
            probeResult.Text = L10n.T("settings.tr.probing");
            var found = new List<string>();
            foreach (var p in TranslationProviderCatalog.All.Where(x => x.IsLocal))
            {
                var (alive, models) = await TranslationService.ProbeLocalServerAsync(p.BaseUrl);
                if (alive) found.Add(string.Format(L10n.T("settings.tr.probeFoundItem"), p.DisplayName(L10n.IsChinese), models.Count));
            }
            probeResult.Text = found.Count > 0 ? string.Join("  ·  ", found) : L10n.T("settings.tr.probeNone");
        }, iconPath: Icons.Cpu, height: 28);

        var oauthRow = new WrapPanel();
        void AddOAuth(string label, TranslationOAuthFlow flow)
        {
            var b = UiKit.ActionButton(label, async () =>
            {
                try
                {
                    probeResult.Text = string.Format(L10n.T("settings.tr.oauthOpening"), label);
                    var done = await TranslationOAuthService.SignInWithBrowserAsync(flow);
                    if (done.IsSuccess && !string.IsNullOrEmpty(done.StoredValue))
                    {
                        apiKeyEdited = true;
                        apiKeyBox.Text = done.StoredValue;
                        await TranslationService.SetApiKeyAsync(done.StoredValue);
                        tr.SelectedEngine = "endpoint";
                        services.SaveConfig();
                        probeResult.Text = string.Format(L10n.T("settings.tr.oauthConnected"), label);
                    }
                }
                catch (Exception ex) { probeResult.Text = string.Format(L10n.T("settings.tr.oauthFailed"), label, ex.Message); }
            }, height: 26);
            b.Margin = new Thickness(0, 0, 6, 6);
            oauthRow.Children.Add(b);
        }
        AddOAuth("TokenDance OAuth", TranslationOAuthFlow.TokenDance);
        AddOAuth("OpenRouter OAuth", TranslationOAuthFlow.OpenRouter);
        AddOAuth("Codex OAuth", TranslationOAuthFlow.CodexAccount);
        AddOAuth("ChatGPT OAuth", TranslationOAuthFlow.ChatGptAccount);

        var cloudProviderBox = LocalizedCombo(
            cl.Provider,
            [
                ("none", L10n.T("settings.cloud.providerNone")),
                ("s3", L10n.T("settings.cloud.providerS3")),
                ("webdav", L10n.T("settings.cloud.providerWebDav")),
                ("imgbb", L10n.T("settings.cloud.providerImgbb")),
                ("custom", L10n.T("settings.cloud.providerCustom")),
            ],
            s => { cl.Provider = s; services.SaveConfig(); },
            width: 200);

        var initialCloudSecret = services.Secrets.TryGetCached(CloudShareService.SecretSlot, out var cachedCloudSecret) ? (cachedCloudSecret ?? "") : "";
        var cloudSecretEdited = false;
        var cloudSecretBox = new TextBox { PasswordChar = '•', Watermark = L10n.T("settings.cloud.secretWatermark"), Text = initialCloudSecret, Width = 280 };
        cloudSecretBox.KeyDown += (_, _) => cloudSecretEdited = true;
        cloudSecretBox.LostFocus += (_, _) =>
        {
            cloudSecretEdited = true;
            var val = cloudSecretBox.Text;
            _ = services.Secrets.SetAsync(CloudShareService.SecretSlot, val);
        };

        _ = LoadTranslatePageSecretsAsync(apiKeyBox, () => apiKeyEdited, cloudSecretBox, () => cloudSecretEdited);

        return PageStack(L10n.T("settings.page.translateCloud"),
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = L10n.T("settings.tr.sectionHeader"), FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText },
                    Row(L10n.T("settings.tr.defaultService"), engineBox),
                    Row(L10n.T("settings.tr.customBaseUrl"), baseUrlBox),
                    Row(L10n.T("settings.tr.model"), modelBox),
                    Row(L10n.T("settings.tr.apiKeyOAuth"), apiKeyBox),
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
                    new TextBlock { Text = L10n.T("settings.cloud.header"), FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.BText },
                    Row(L10n.T("settings.cloud.provider"), cloudProviderBox),
                    Row(L10n.T("settings.cloud.s3Endpoint"), TextField(cl.Endpoint, v => { cl.Endpoint = v; services.SaveConfig(); })),
                    Row(L10n.T("settings.cloud.bucket"), TextField(cl.Bucket, v => { cl.Bucket = v; services.SaveConfig(); })),
                    Row(L10n.T("settings.cloud.accessKeyId"), TextField(cl.AccessKeyId, v => { cl.AccessKeyId = v; services.SaveConfig(); })),
                    Row(L10n.T("settings.cloud.publicBaseUrl"), TextField(cl.PublicBaseUrl, v => { cl.PublicBaseUrl = v; services.SaveConfig(); })),
                    Row(L10n.T("settings.cloud.webdavUrl"), TextField(cl.WebDavUrl, v => { cl.WebDavUrl = v; services.SaveConfig(); })),
                    Row(L10n.T("settings.cloud.secretToken"), cloudSecretBox),
                },
            }));
    }

    private async Task LoadTranslatePageSecretsAsync(
        TextBox apiKeyBox,
        Func<bool> isApiKeyEdited,
        TextBox cloudSecretBox,
        Func<bool> isCloudSecretEdited)
    {
        try
        {
            var apiTask = TranslationService.GetApiKeyAsync();
            var cloudTask = services.Secrets.GetAsync(CloudShareService.SecretSlot);
            await Task.WhenAll(apiTask, cloudTask);
            var apiVal = await apiTask ?? "";
            var cloudVal = await cloudTask ?? "";
            if (!isApiKeyEdited())
                apiKeyBox.Text = apiVal;
            if (!isCloudSecretEdited())
                cloudSecretBox.Text = cloudVal;
        }
        catch { }
    }

    private Control BuildAboutPage()
    {
        var updateLabel = new TextBlock { Text = string.Format(L10n.T("settings.version"), AppInfo.Version), FontSize = 13, Foreground = Palette.BText };
        return PageStack(L10n.T("settings.page.advancedAbout"),
            UiKit.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = L10n.T("settings.about.appName"), FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Palette.BText },
                    updateLabel,
                    new TextBlock { Text = L10n.T("settings.about.descLinux"), FontSize = 12.5, Foreground = Palette.BTextMuted, TextWrapping = TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children =
                        {
                            UiKit.ActionButton(L10n.T("settings.about.checkUpdates"), async () =>
                            {
                                updateLabel.Text = L10n.T("update.checking");
                                var rel = await UpdateService.CheckLatestAsync();
                                updateLabel.Text = rel is null
                                    ? string.Format(L10n.T("settings.about.versionOffline"), AppInfo.Version)
                                    : rel.HasUpdate
                                        ? string.Format(L10n.T("settings.about.updateAvailable"), rel.Tag)
                                        : string.Format(L10n.T("settings.about.upToDate"), AppInfo.Version);
                            }, primary: true, iconPath: Icons.RefreshCw, height: 30),
                            UiKit.ActionButton(L10n.T("settings.about.registerProtocol"), () =>
                            {
                                LinuxSystemIntegration.EnsureUrlProtocol();
                                updateLabel.Text = L10n.T("settings.about.protocolRegistered");
                            }, height: 30),
                            UiKit.ActionButton(L10n.T("tray.openDataFolder"), () => LinuxSystemIntegration.OpenFolder(services.Paths.DataDir), iconPath: Icons.Folder, height: 30),
                        },
                    },
                },
            }));
    }

    private static ComboBox LocalizedCombo<T>(T current, (T Value, string Label)[] options, Action<T> onChanged, double width)
    {
        var selectedIndex = Array.FindIndex(options, o => EqualityComparer<T>.Default.Equals(o.Value, current));
        if (selectedIndex < 0) selectedIndex = 0;
        var box = new ComboBox
        {
            ItemsSource = options.Select(o => o.Label).ToArray(),
            SelectedIndex = selectedIndex,
            Width = width,
        };
        box.SelectionChanged += (_, _) =>
        {
            var idx = box.SelectedIndex;
            if (idx >= 0 && idx < options.Length)
                onChanged(options[idx].Value);
        };
        return box;
    }

    private static void SetButtonLabel(Button button, string text)
    {
        if (button.Content is StackPanel sp && sp.Children.OfType<TextBlock>().FirstOrDefault() is { } tb)
            tb.Text = text;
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
