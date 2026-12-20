/**
 * [INPUT]: 依赖 Shell/AppServices、Capture/*、Ocr/*、QuickAccess/*、Pin/*、Annotate/*、Composer/*、Clipboard/*、Translate/*、Recording/*、Settings/*、Onboarding/*、Rockshot.Core（Input/Ocr/Clips/Config）、Rockshot.Linux
 * [OUTPUT]: AppController（全应用唯一调度中心：快捷键/托盘/CLI/rockshot:// 分派、OCR 表格代码二维码识别、翻译、云分享、退出清理）
 * [POS]: 编排所有子系统，严格不碰底层像素与数据库。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Avalonia;
using Avalonia.Threading;
using Rockshot.App.Annotate;
using Rockshot.App.Capture;
using Rockshot.App.Clipboard;
using Rockshot.App.Composer;
using Rockshot.App.Infrastructure;
using Rockshot.App.Ocr;
using Rockshot.App.Onboarding;
using Rockshot.App.Pin;
using Rockshot.App.QuickAccess;
using Rockshot.App.Recording;
using Rockshot.App.Settings;
using Rockshot.App.Translate;
using Rockshot.App.Updates;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Input;
using Rockshot.Core.Ocr;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Shell;

internal enum AppCommand
{
    CaptureArea, CaptureFullscreen, CaptureWindow, RepeatArea, DelayedCapture, ScrollingCapture,
    Record, Translate, CaptureText, PickColor,
    OpenClipboard, OpenAnnotate, OpenComposer, OpenSettings,
    TogglePauseClipboard, PauseClipboard30m, IgnoreNextCopy, CollectPasteStack,
    OpenDataFolder, CheckForUpdates, Quit,
}

internal sealed class AppController : IQuickAccessActions, IDisposable
{
    private readonly AppServices services;

    public CaptureService Capture { get; }
    public PostCaptureHandler PostCapture { get; }
    public QuickAccessManager QuickAccess { get; }
    public ClipboardPanel Panel { get; }
    public RecordingController Recording { get; }
    public PasteQueueService PasteQueue { get; }

    public Action? RequestQuit { get; set; }

    public AppController(AppServices services)
    {
        this.services = services;
        TranslationService.Initialize(services.Secrets);
        TranslationOAuthService.Initialize(services.Secrets);

        Capture = new CaptureService(
            () => services.Config.Capture.ShowCursor,
            () => services.Config.Capture.ShowMagnifier,
            services.Capabilities,
            services.ClipboardBackend,
            () => services.Config.Capture.ShowShortcutTips,
            () => services.Config.Capture.IncludeRockshotInScreenshots);

        PostCapture = new PostCaptureHandler(
            () => services.Config,
            services.Paths,
            services.Library,
            services.ClipboardBackend,
            () => services.ClipboardMonitor.SuppressSelfWrite());

        QuickAccess = new QuickAccessManager(() => services.Config, this);
        Recording = new RecordingController(services, Capture, Notify);
        PasteQueue = new PasteQueueService(services.Library, services);

        Panel = new ClipboardPanel(services.Library)
        {
            OpenSettings = () => SettingsWindow.ShowSingle(services),
            EnqueuePaste = PasteQueue.Enqueue,
            Toast = msg => Notify("Rockshot", msg),
            TranslateItem = item => _ = TranslateFeedItemAsync(item),
            OpenEditor = (path, item) =>
            {
                if (item is ClipFeedItem) AnnotateWindow.Open(ImageCodec.Load(path), null);
                else AnnotateWindow.OpenFile(path);
            },
            ShareToCloud = path => _ = ShareFileAsync(path),
            ExcludeSourceApp = appId =>
            {
                if (!services.Config.Clipboard.ExcludedApps.Contains(appId, StringComparer.OrdinalIgnoreCase))
                {
                    services.Config.Clipboard.ExcludedApps.Add(appId.ToLowerInvariant());
                    services.SaveConfig();
                    Notify("Rockshot", $"Excluded {appId} from clipboard history");
                }
            },
            PasteOnSelectProvider = () => services.Config.Clipboard.PasteOnSelect,
            OnItemCopied = copiedItem =>
            {
                services.ClipboardMonitor.SuppressSelfWrite();
                if (services.Config.Clipboard.PasteOnSelect)
                {
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(120);
                        services.ClipboardBackend.SendPaste();
                    });
                }
            },
            CopyTransformedText = txt =>
            {
                services.ClipboardMonitor.SuppressSelfWrite();
                services.ClipboardBackend.WriteText(txt);
            },
        };

        Capture.ChromeVisibilityRequested += QuickAccess.SetChromeVisible;
        PostCapture.QuickAccessRequested += QuickAccess.Add;
        PostCapture.AnnotateRequested += saved => AnnotateWindow.OpenFile(saved.Path);
        PostCapture.PinRequested += saved => PinWindow.Open(ImageCodec.Load(saved.Path));

        AnnotateWindow.Saved = path =>
        {
            services.Library.NotifyFileChanged(path);
            QuickAccess.RefreshFile(path);
        };
        AnnotateWindow.DefaultDirectory = () => PostCapture.InitialExportDirectory;
        AnnotateWindow.WatermarkText = () => services.Config.Annotate.WatermarkText is { Length: > 0 } t ? t : "Rockshot";
        AnnotateWindow.WatermarkTextUsed = text =>
        {
            if (text == services.Config.Annotate.WatermarkText) return;
            services.Config.Annotate.WatermarkText = text;
            services.SaveConfig();
        };
        AnnotateWindow.LastSolidColor = () => services.Config.Annotate.LastSolidColor;
        AnnotateWindow.LastSolidColorUsed = hex =>
        {
            if (string.Equals(hex, services.Config.Annotate.LastSolidColor, StringComparison.OrdinalIgnoreCase)) return;
            services.Config.Annotate.LastSolidColor = hex;
            services.SaveConfig();
        };
        AnnotateWindow.ShowSidebarOnOpen = () => services.Config.Annotate.ShowSidebarOnOpen;
        AnnotateWindow.ScrollWheelAdjustEnabled = () => services.Config.Annotate.ScrollWheelAdjustEnabled;
        AnnotateWindow.ToolDefaults = () => services.Config.Annotate;
        AnnotateWindow.ToolDefaultsChanged = _ => services.SaveConfig();
        AnnotateWindow.ShowSidebarOnOpenChanged = show =>
        {
            if (services.Config.Annotate.ShowSidebarOnOpen == show) return;
            services.Config.Annotate.ShowSidebarOnOpen = show;
            services.SaveConfig();
        };
        AnnotateWindow.CopyBitmap = bmp =>
        {
            services.ClipboardMonitor.SuppressSelfWrite();
            services.ClipboardBackend.WriteImagePng(ImageCodec.Encode(bmp, ImageFormat.Png));
        };
        AnnotateWindow.ShareFile = path => _ = ShareFileAsync(path);
        AnnotateWindow.Library = services.Library;
        ComposerWindow.Library = services.Library;

        PinWindow.OpenInEditor = image => AnnotateWindow.Open(image, null);
        PinWindow.TranslateRecognizedText = text => OpenTranslationCard(text);
        PinWindow.ConfigAccessor = () => services.Config;
        PinWindow.SaveConfigAction = services.SaveConfig;
        PinShelfManager.Shared.OpenInEditor = image => AnnotateWindow.Open(image, null);
        PinShelfManager.Shared.OpenInBento = images =>
        {
            var w = ComposerWindow.Open(ComposerMode.Bento, []);
            w.AddImages(images);
        };

        services.Hotkeys.Triggered += action => Dispatcher.UIThread.Post(() => _ = RunAsync(action));
    }

    public void Start(bool background)
    {
        var conflicts = services.Hotkeys.Apply(services.Config.Shortcuts);
        services.ClipboardMonitor.Start();
        services.Library.Prune();

        if (conflicts.Count > 0)
            Notify("Rockshot Hotkey Conflict", string.Join(", ", conflicts.Select(c => services.Config.Shortcuts[c])));
        if (!background)
            WelcomeWindow.ShowOnce(services.Paths.DataDir, services.Config, services.Capabilities, () => SettingsWindow.ShowSingle(services));

        _ = Task.Run(async () =>
        {
            var rel = await UpdateService.CheckLatestAsync();
            if (rel is { HasUpdate: true })
                Notify("Rockshot Update", $"New version {rel.Tag} is available.");
        });
    }

    public void HandleExternalArgs(string[] args)
    {
        if (DeepLink.FromArgs(args) is { } link)
        {
            Open(link);
            return;
        }
        var cmd = args.FirstOrDefault()?.ToLowerInvariant();
        switch (cmd)
        {
            case "--background": break;
            case "--clipboard": Panel.ShowPanel(); break;
            case "--capture-area": _ = RunAsync(ShortcutAction.Area); break;
            default: SettingsWindow.ShowSingle(services); break;
        }
    }

    public void Open(DeepLink link)
    {
        switch (link.Kind)
        {
            case DeepLinkKind.Run: _ = RunAsync(link.Action); break;
            case DeepLinkKind.Settings: SettingsWindow.ShowSingle(services, link.Page ?? "general"); break;
            case DeepLinkKind.Tool: OpenTool(link.Tool ?? "", link.Files); break;
        }
    }

    private void OpenTool(string tool, IReadOnlyList<string> files)
    {
        switch (tool)
        {
            case "measure": _ = MeasureScreenAsync(); break;
            case "combine": ComposerWindow.Open(ComposerMode.Stitch, files); break;
            case "bento": ComposerWindow.Open(ComposerMode.Bento, files); break;
            case "slicer": ComposerWindow.Open(ComposerMode.Slicer, files.Take(1)); break;
            default: Notify("Rockshot", $"Unsupported tool: {tool}"); break;
        }
    }

    private async Task MeasureScreenAsync()
    {
        var shots = await Capture.FullscreenAsync();
        if (shots.FirstOrDefault() is { } s)
            AnnotateWindow.Open(s.Image, null, AnnotateTool.Measure);
    }

    public Task RunAsync(AppCommand cmd) => cmd switch
    {
        AppCommand.CaptureArea => RunAsync(ShortcutAction.Area),
        AppCommand.CaptureFullscreen => RunAsync(ShortcutAction.Fullscreen),
        AppCommand.CaptureWindow => RunAsync(ShortcutAction.ActiveWindow),
        AppCommand.RepeatArea => RunAsync(ShortcutAction.RepeatArea),
        AppCommand.DelayedCapture => RunAsync(ShortcutAction.DelayedCapture),
        AppCommand.ScrollingCapture => RunAsync(ShortcutAction.ScrollingCapture),
        AppCommand.Record => RunAsync(ShortcutAction.Record),
        AppCommand.Translate => RunAsync(ShortcutAction.Translate),
        AppCommand.CaptureText => RunAsync(ShortcutAction.Ocr),
        AppCommand.PickColor => RunAsync(ShortcutAction.PickColor),
        AppCommand.OpenClipboard => RunAsync(ShortcutAction.Clipboard),
        AppCommand.OpenAnnotate => RunAsync(ShortcutAction.Annotate),
        AppCommand.OpenComposer => RunAsync(ShortcutAction.ComposeBento),
        AppCommand.TogglePauseClipboard => RunSync(() => services.ClipboardMonitor.Paused = !services.ClipboardMonitor.Paused),
        AppCommand.PauseClipboard30m => RunSync(() => services.ClipboardMonitor.PauseFor(ClipboardMonitor.TimedPauseDuration)),
        AppCommand.IgnoreNextCopy => RunSync(() => services.ClipboardMonitor.IgnoreNext()),
        AppCommand.CollectPasteStack => RunSync(() => PasteQueue.StartCollecting()),
        AppCommand.OpenSettings => RunSync(() => SettingsWindow.ShowSingle(services)),
        AppCommand.OpenDataFolder => RunSync(() => LinuxSystemIntegration.OpenFolder(services.Paths.DataDir)),
        AppCommand.CheckForUpdates => RunSync(() => SettingsWindow.ShowSingle(services, "about")),
        AppCommand.Quit => RunSync(() => RequestQuit?.Invoke()),
        _ => Task.CompletedTask,
    };

    public async Task RunAsync(ShortcutAction action)
    {
        try
        {
            switch (action)
            {
                case ShortcutAction.Fullscreen:
                    services.PlayShutter();
                    foreach (var s in await Capture.FullscreenAsync()) { PostCapture.Handle(s); s.Image.Dispose(); }
                    break;
                case ShortcutAction.Area:
                    if (await Capture.AreaAsync() is { } area) { services.PlayShutter(); PostCapture.Handle(area); area.Image.Dispose(); }
                    break;
                case ShortcutAction.RepeatArea:
                    if (await Capture.RepeatAreaAsync() is { } rep) { services.PlayShutter(); PostCapture.Handle(rep); rep.Image.Dispose(); }
                    break;
                case ShortcutAction.ActiveWindow:
                    if (await Capture.ActiveWindowAsync() is { } win) { services.PlayShutter(); PostCapture.Handle(win); win.Image.Dispose(); }
                    break;
                case ShortcutAction.DelayedCapture:
                    if (await Capture.DelayedAsync(services.Config.Capture.DelayedCaptureSeconds) is { } del) { services.PlayShutter(); PostCapture.Handle(del); del.Image.Dispose(); }
                    break;
                case ShortcutAction.ScrollingCapture:
                    if (await Capture.ScrollingAsync() is { } scr) { services.PlayShutter(); PostCapture.Handle(scr); scr.Image.Dispose(); }
                    break;
                case ShortcutAction.PickColor:
                    await Capture.AreaAsync(colorPickerOnly: true);
                    break;
                case ShortcutAction.Ocr:
                    await CaptureOcrAsync();
                    break;
                case ShortcutAction.Translate:
                    await CaptureTranslateAsync();
                    break;
                case ShortcutAction.Clipboard:
                    Panel.ShowPanel();
                    break;
                case ShortcutAction.Annotate:
                    OpenLatestInAnnotate();
                    break;
                case ShortcutAction.ComposeBento:
                    ComposerWindow.Open(ComposerMode.Bento, []);
                    break;
                case ShortcutAction.Record:
                    await Recording.ToggleAsync();
                    break;
            }
        }
        catch (Exception e)
        {
            Log.Error($"Action {action} failed", e);
            Notify("Rockshot Error", e.Message);
        }
    }

    private async Task CaptureOcrAsync()
    {
        var shot = await Capture.AreaAsync(tipMode: Rockshot.Core.Capture.CaptureTipMode.Text);
        if (shot is null) return;

        var ocrCfg = services.Config.Ocr;
        var plan = OcrResultSession.ResolveDelivery(ocrCfg.AfterAction, ocrCfg.WindowAutoCopy, shot.AltHeld);
        if (plan.OpenWindow)
        {
            await OpenOcrWindowForShotAsync(shot, plan.AutoCopy);
            return;
        }

        try
        {
            await RunFastCopyOcrAsync(shot);
        }
        finally
        {
            shot.Image.Dispose();
        }
    }

    private async Task RunFastCopyOcrAsync(CapturedShot shot)
    {
        var qr = await LinuxOcrEngine.DecodeQrAsync(shot.Image);
        if (!string.IsNullOrWhiteSpace(qr))
        {
            CopyOcrText(qr);
            Notify(L10n.T("notify.qrCopied"), qr);
            return;
        }

        var ocr = await LinuxOcrEngine.RecognizeAsync(shot.Image);
        if (string.IsNullOrWhiteSpace(ocr.PlainText))
        {
            Notify(L10n.T("notify.noText"), LinuxOcrEngine.IsAvailable ? L10n.T("notify.noTextBody") : "Install tesseract-ocr for offline OCR.");
            return;
        }

        var structured = OcrStructuredAnalyzer.Analyze(ocr.Lines);
        switch (structured.Kind)
        {
            case OcrStructuredKind.Table when structured.Table is { } table:
                CopyOcrTable(table.Tsv, table.Html);
                Notify(string.Format(L10n.T("notify.tableCopied"), table.RowCount, table.ColumnCount), L10n.T("notify.tableCopiedBody"));
                break;
            case OcrStructuredKind.Code when structured.Code is { } code:
                CopyOcrText(code.Text);
                Notify(string.Format(L10n.T("notify.codeCopied"), code.Text.Split('\n').Length), code.Text[..Math.Min(120, code.Text.Length)]);
                break;
            default:
                var outText = structured.PreferredText;
                CopyOcrText(outText);
                Notify(string.Format(L10n.T("notify.textCopied"), outText.Length), outText[..Math.Min(120, outText.Length)]);
                break;
        }
    }

    private async Task OpenOcrWindowForShotAsync(CapturedShot shot, bool autoCopy)
    {
        var card = OcrResultCard.OpenRecognizing(
            shot.ScreenRect,
            copyText: CopyOcrText,
            copyTable: CopyOcrTable,
            onTranslate: (text, anchorPos, isPinned, _, handoffImage) =>
            {
                using (handoffImage)
                {
                    OpenTranslationCard(text, initialPinned: isPinned, initialPosition: anchorPos, capturedImage: handoffImage);
                }
            },
            resnipAsync: onSelected => ResnipForOcrCardAsync(autoCopy, onSelected),
            openSettings: () => SettingsWindow.ShowSingle(services, "ocr"),
            sourceAppName: shot.AppName,
            capturedImage: shot.Image,
            getShowsImagePane: () => services.Config.Capture.ComparisonWindowShowsImagePane,
            setShowsImagePane: show =>
            {
                services.Config.Capture.ComparisonWindowShowsImagePane = show;
                services.SaveConfig();
            });

        var recognized = await RecognizeShotForCardAsync(shot, autoCopy);
        if (!string.IsNullOrWhiteSpace(recognized.ErrorMessage))
        {
            card.FailRecognition(recognized.ErrorMessage);
            return;
        }
        card.CompleteRecognition(recognized.Text, recognized.Structured, recognized.AutoCopied, recognized.IsQrCode, recognized.SourceAppName);
    }

    private async Task<OcrResnipResult?> ResnipForOcrCardAsync(bool autoCopy, Action<SKRectI, SKBitmap?> onSelected)
    {
        var shot = await Capture.AreaAsync(tipMode: Rockshot.Core.Capture.CaptureTipMode.Text);
        if (shot is null) return null;
        onSelected(shot.ScreenRect, shot.Image);
        return await RecognizeShotForCardAsync(shot, autoCopy);
    }

    private async Task<OcrResnipResult> RecognizeShotForCardAsync(CapturedShot shot, bool autoCopy)
    {
        try
        {
            var qr = await LinuxOcrEngine.DecodeQrAsync(shot.Image);
            if (!string.IsNullOrWhiteSpace(qr))
            {
                if (autoCopy) CopyOcrText(qr);
                return new OcrResnipResult(qr, null, shot.ScreenRect, shot.AppName, IsQrCode: true, AutoCopied: autoCopy);
            }

            var ocr = await LinuxOcrEngine.RecognizeAsync(shot.Image);
            var structured = OcrStructuredAnalyzer.Analyze(ocr.Lines);
            var text = structured.PreferredText;
            if (string.IsNullOrWhiteSpace(text))
            {
                var msg = LinuxOcrEngine.IsAvailable ? L10n.T("ocr.noTextInline") : "Install tesseract-ocr for offline OCR.";
                return new OcrResnipResult("", null, shot.ScreenRect, shot.AppName, ErrorMessage: msg);
            }

            if (autoCopy)
            {
                if (structured.Kind == OcrStructuredKind.Table && structured.Table is { } table)
                    CopyOcrTable(table.Tsv, table.Html);
                else
                    CopyOcrText(text);
            }

            return new OcrResnipResult(text, structured, shot.ScreenRect, shot.AppName, IsQrCode: false, AutoCopied: autoCopy);
        }
        catch (Exception e)
        {
            Log.Warn($"OCR window recognition failed: {e.Message}");
            return new OcrResnipResult("", null, shot.ScreenRect, shot.AppName, ErrorMessage: e.Message);
        }
        finally
        {
            shot.Image.Dispose();
        }
    }

    private void CopyOcrText(string text)
    {
        services.ClipboardMonitor.SuppressSelfWrite();
        services.ClipboardBackend.WriteText(text);
    }

    private void CopyOcrTable(string tsv, string html)
    {
        services.ClipboardMonitor.SuppressSelfWrite();
        services.ClipboardBackend.WriteHtml(html, tsv);
    }

    private async Task CaptureTranslateAsync()
    {
        var shot = await Capture.AreaAsync(tipMode: Rockshot.Core.Capture.CaptureTipMode.Text);
        if (shot is null) return;
        var card = OpenRecognizingTranslationCard(capturedImage: shot.Image);
        try
        {
            var ocr = await LinuxOcrEngine.RecognizeAsync(shot.Image);
            if (string.IsNullOrWhiteSpace(ocr.PlainText))
            {
                card.FailRecognition(LinuxOcrEngine.IsAvailable ? L10n.T("translate.noTextInline") : "Install tesseract-ocr for offline OCR.");
                return;
            }
            card.CompleteRecognition(ocr.PlainText);
        }
        catch (Exception e)
        {
            Log.Warn($"Snip translation OCR failed: {e.Message}");
            card.FailRecognition(e.Message);
        }
        finally
        {
            shot.Image.Dispose();
        }
    }

    private async Task TranslateFeedItemAsync(FeedItem item)
    {
        if (ClipLibrary.IsImageItem(item))
        {
            using var bmp = services.Library.LoadImage(item);
            if (bmp is null) return;
            var ocr = await LinuxOcrEngine.RecognizeAsync(bmp);
            OpenTranslationCard(ocr.PlainText, capturedImage: bmp);
        }
        else if (item is ClipFeedItem cf)
        {
            OpenTranslationCard(cf.Record.PlainText ?? cf.Record.Title);
        }
    }

    public TranslationCard OpenRecognizingTranslationCard(SKBitmap? capturedImage = null)
    {
        var card = CreateTranslationCard("", autoStart: false, capturedImage: capturedImage);
        card.EnterRecognizingState();
        card.Show();
        return card;
    }

    public TranslationCard OpenTranslationCard(
        string text,
        bool initialPinned = false,
        PixelPoint? initialPosition = null,
        SKBitmap? capturedImage = null)
    {
        var card = CreateTranslationCard(text, autoStart: true, initialPinned: initialPinned, initialPosition: initialPosition, capturedImage: capturedImage);
        card.Show();
        if (initialPosition is { } pos)
            card.Position = pos;
        card.Activate();
        return card;
    }

    private TranslationCard CreateTranslationCard(
        string text,
        bool autoStart,
        bool initialPinned = false,
        PixelPoint? initialPosition = null,
        SKBitmap? capturedImage = null) =>
        new(
            text,
            services.Config.Translate,
            copied =>
            {
                services.ClipboardMonitor.SuppressSelfWrite();
                services.ClipboardBackend.WriteText(copied);
            },
            resnipAsync: async onSelected =>
            {
                var shot = await Capture.AreaAsync(tipMode: Rockshot.Core.Capture.CaptureTipMode.Text);
                if (shot is null) return null;
                try
                {
                    onSelected(shot.Image);
                    var ocr = await LinuxOcrEngine.RecognizeAsync(shot.Image);
                    return new TranslationResnipResult(ocr.PlainText);
                }
                finally
                {
                    shot.Image.Dispose();
                }
            },
            openSettings: () => SettingsWindow.ShowSingle(services, "translate"),
            autoStart: autoStart,
            initialPinned: initialPinned,
            initialPosition: initialPosition,
            capturedImage: capturedImage,
            getShowsImagePane: () => services.Config.Capture.ComparisonWindowShowsImagePane,
            setShowsImagePane: show =>
            {
                services.Config.Capture.ComparisonWindowShowsImagePane = show;
                services.SaveConfig();
            });

    private void OpenLatestInAnnotate()
    {
        var latest = services.Library.RecentImages(1).FirstOrDefault();
        if (latest is not null && services.Library.ResolveImagePath(latest) is { } path)
            AnnotateWindow.OpenFile(path);
        else
            _ = RunAsync(ShortcutAction.Area);
    }

    private async Task ShareFileAsync(string path)
    {
        var res = await services.Cloud.UploadAsync(path, services.Config.Cloud);
        if (res.Ok && res.Url is not null)
        {
            services.ClipboardMonitor.SuppressSelfWrite();
            services.ClipboardBackend.WriteText(res.Url);
            Notify("Cloud Share Ready", res.Url);
        }
        else
        {
            Notify("Cloud Share", res.Error ?? "Configure Cloud Share in Settings.");
        }
    }

    // IQuickAccessActions
    public void CopyShot(SavedShot shot)
    {
        services.ClipboardMonitor.SuppressSelfWrite();
        using var bmp = ImageCodec.Load(shot.Path);
        services.ClipboardBackend.WriteImagePng(ImageCodec.Encode(bmp, ImageFormat.Png));
    }
    public void AnnotateShot(SavedShot shot) => AnnotateWindow.OpenFile(shot.Path);
    public void PinShot(SavedShot shot) => PinWindow.Open(ImageCodec.Load(shot.Path));
    public void TranslateShot(SavedShot shot) => _ = Task.Run(async () =>
    {
        using var bmp = ImageCodec.Load(shot.Path);
        var ocr = await LinuxOcrEngine.RecognizeAsync(bmp);
        var copy = bmp.Copy();
        Dispatcher.UIThread.Post(() =>
        {
            using (copy)
            {
                OpenTranslationCard(ocr.PlainText, capturedImage: copy);
            }
        });
    });
    public void ShareShot(SavedShot shot) => _ = ShareFileAsync(shot.Path);
    public void DeleteShot(SavedShot shot) { try { File.Delete(shot.Path); } catch { } }
    public void OpenShotFolder(SavedShot shot) => LinuxSystemIntegration.OpenFolder(shot.Path);

    private static void Notify(string title, string body) => LinuxSystemIntegration.Notify(title, body);
    private static Task RunSync(Action a) { a(); return Task.CompletedTask; }

    public void Dispose()
    {
        QuickAccess.CloseAll();
        PinShelfManager.Shared.Shutdown();
        Recording.Dispose();
    }
}
