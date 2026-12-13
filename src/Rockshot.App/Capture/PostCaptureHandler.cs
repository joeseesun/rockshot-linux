/**
 * [INPUT]: 依赖 Rockshot.Core（Capture/CaptureNaming、Config、Storage）、Rockshot.Linux（ImageCodec/ClipboardBackend）、Clipboard/ClipLibrary
 * [OUTPUT]: SavedShot、PostCaptureHandler（截图后保存、复制、入库、快速访问、自动标注分流）
 * [POS]: 所有截图出口的统一收尾器。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Storage;
using Rockshot.Linux;

namespace Rockshot.App.Capture;

internal sealed record SavedShot(string Path, int Width, int Height, long ByteSize);

internal sealed class PostCaptureHandler
{
    private readonly Func<RockshotConfig> configAccessor;
    private readonly AppPaths paths;
    private readonly ClipLibrary library;
    private readonly LinuxClipboardBackend clipboard;
    private readonly Action suppressSelfWrite;

    public event Action<SavedShot>? QuickAccessRequested;
    public event Action<SavedShot>? AnnotateRequested;
    public event Action<SavedShot>? PinRequested;

    public PostCaptureHandler(
        Func<RockshotConfig> configAccessor,
        AppPaths paths,
        ClipLibrary library,
        LinuxClipboardBackend clipboard,
        Action suppressSelfWrite)
    {
        this.configAccessor = configAccessor;
        this.paths = paths;
        this.library = library;
        this.clipboard = clipboard;
        this.suppressSelfWrite = suppressSelfWrite;
    }

    public string InitialExportDirectory => AppPaths.ExpandHome(configAccessor().General.ExportLocation);

    public SavedShot Handle(CapturedShot shot)
    {
        var cfg = configAccessor();
        var after = cfg.AfterCapture;
        var ext = ImageCodec.Extension(cfg.Capture.Format);
        var targetDir = after.Save ? InitialExportDirectory : paths.TempCapturesDir;
        Directory.CreateDirectory(targetDir);

        var dest = CaptureNaming.Resolve(
            targetDir,
            cfg.Capture.ScreenshotTemplate,
            CaptureKind.Screenshot,
            DateTime.Now,
            new NamingContext(shot.AppName, shot.WindowTitle),
            ext);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

        var bytes = ImageCodec.Encode(shot.Image, cfg.Capture.Format);
        File.WriteAllBytes(dest, bytes);
        var saved = new SavedShot(dest, shot.Image.Width, shot.Image.Height, bytes.Length);

        if (cfg.History.Enabled)
        {
            library.RecordCapture(new CaptureRecord
            {
                Id = Guid.NewGuid(),
                FilePath = dest,
                CaptureType = CaptureType.Screenshot,
                CapturedAt = DateTimeOffset.UtcNow,
                Width = shot.Image.Width,
                Height = shot.Image.Height,
                ByteSize = bytes.Length,
                IsTemporary = !after.Save,
            });
        }

        if (after.CopyFile)
        {
            suppressSelfWrite();
            var png = cfg.Capture.Format == ImageFormat.Png
                ? bytes
                : ImageCodec.Encode(shot.Image, ImageFormat.Png);
            clipboard.WriteImagePng(png);
        }

        if (shot.PinImmediately)
            PinRequested?.Invoke(saved);
        else if (shot.AnnotateImmediately || after.OpenAnnotate)
            AnnotateRequested?.Invoke(saved);
        else if (after.QuickAccess && cfg.QuickAccess.Enabled)
            QuickAccessRequested?.Invoke(saved);

        Log.Info($"Screenshot saved: {dest} ({saved.Width}x{saved.Height})");
        return saved;
    }
}
