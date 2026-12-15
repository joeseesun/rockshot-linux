/**
 * [INPUT]: 依赖 Rockshot.Core（Clips/Storage/Config）、Rockshot.Linux（ClipboardBackend/OcrEngine/ImageCodec）
 * [OUTPUT]: ClipLibrary（剪贴与截图统一入库、查询、OCR 后台索引、收藏/标签/删除/淘汰、复制到系统剪贴板、AI/Markdown 导出）
 * [POS]: 剪贴板与截图融合资料库服务，驱动面板、粘贴栈、标注与拼图选图器。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.App.Infrastructure;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Storage;
using Rockshot.Linux;
using SkiaSharp;

namespace Rockshot.App.Clipboard;

internal sealed class ClipLibrary
{
    private readonly LibraryStore store;
    private readonly PayloadStore payloads;
    private readonly Func<RockshotConfig> configAccessor;
    private readonly LinuxClipboardBackend backend;
    private readonly SemaphoreSlim ocrGate = new(1, 1);
    private readonly object snapshotLock = new();
    private int storeVersion;
    private (int Version, bool IncludeCaptures, IReadOnlyList<FeedItem> Feed, IReadOnlyList<string> Tags)? cachedSnapshot;

    public event Action? Changed;

    public ClipLibrary(LibraryStore store, PayloadStore payloads, Func<RockshotConfig> configAccessor, LinuxClipboardBackend backend)
    {
        this.store = store;
        this.payloads = payloads;
        this.configAccessor = configAccessor;
        this.backend = backend;
        this.store.Changed += InvalidateSnapshot;
    }

    private void InvalidateSnapshot()
    {
        Interlocked.Increment(ref storeVersion);
        lock (snapshotLock)
            cachedSnapshot = null;
    }

    private (IReadOnlyList<FeedItem> Feed, IReadOnlyList<string> Tags) GetOrBuildSnapshot()
    {
        var includeCaptures = configAccessor().Clipboard.IncludeCaptures;
        var versionBefore = Volatile.Read(ref storeVersion);
        lock (snapshotLock)
        {
            if (cachedSnapshot is { } hit && hit.Version == versionBefore && hit.IncludeCaptures == includeCaptures)
                return (hit.Feed, hit.Tags);
        }

        var clips = store.AllClips();
        var captureTags = store.CaptureTags();
        var captures = includeCaptures ? store.AllCaptures() : [];
        var favoriteCaptureIds = includeCaptures ? store.FavoriteCaptureIds() : new HashSet<Guid>();
        var captureTexts = includeCaptures ? store.CaptureTexts() : new Dictionary<Guid, string>();

        var built = FeedBuilder.Build(
            clips,
            captures,
            favoriteCaptureIds,
            captureTexts,
            includeCaptures,
            captureTags);

        var tags = clips
            .SelectMany(c => c.Tags)
            .Concat(captureTags.Values.SelectMany(t => t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

        lock (snapshotLock)
        {
            if (Volatile.Read(ref storeVersion) == versionBefore)
                cachedSnapshot = (versionBefore, includeCaptures, built, tags);
        }
        return (built, tags);
    }

    public LibraryStore Store => store;
    public PayloadStore Payloads => payloads;

    public ClipRecord? Ingest(ClipboardSnapshot snapshot, bool forceCollect = false)
    {
        if (snapshot.IsEmpty) return null;
        var cfg = configAccessor().Clipboard;
        if (!cfg.Enabled && !forceCollect) return null;

        var effective = ClipboardCapturePolicy.Apply(snapshot, cfg, isOwnWrite: false, isLiveCollecting: forceCollect);
        if (effective is null) return null;
        snapshot = effective;

        var kind = ClipClassifier.Classify(snapshot);
        var hash = snapshot.ContentHash();
        var now = DateTimeOffset.UtcNow;

        var candidate = new ClipRecord
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            Title = ClipTitleBuilder.Title(snapshot, kind),
            PlainText = kind is ClipKind.Image or ClipKind.File ? null : snapshot.PlainText,
            ContentHash = hash,
            SourceAppId = snapshot.SourceAppId,
            SourceAppName = snapshot.SourceAppName,
            CreatedAt = now,
            LastUsedAt = now,
            ByteSize = snapshot.ByteSize,
            ImageWidth = snapshot.ImageWidth,
            ImageHeight = snapshot.ImageHeight,
            FilePaths = snapshot.FilePaths.Count > 0 ? string.Join("\n", snapshot.FilePaths) : null,
        };

        var (saved, isNew) = store.UpsertClip(candidate);
        if (isNew)
            payloads.Write(saved.Id, snapshot.Representations, snapshot.ImagePng, null);

        Prune();
        Changed?.Invoke();

        if (isNew && cfg.RecognizeImageText && kind == ClipKind.Image && snapshot.ImagePng is { Length: > 0 })
            _ = Task.Run(() => IndexImageOcrAsync(saved.Id, snapshot.ImagePng));

        return saved;
    }

    public void RecordCapture(CaptureRecord record)
    {
        store.AddCapture(record);
        Prune();
        Changed?.Invoke();
    }

    public IReadOnlyList<FeedItem> QueryFeed(FeedCategory category = FeedCategory.All, string? search = null, string? tag = null)
    {
        var (built, _) = GetOrBuildSnapshot();
        var filter = new FeedFilter(category, tag, null, search ?? "");
        return FeedBuilder.Filter(built, filter, FeedCategories.Memberships);
    }

    public IReadOnlyList<string> AllTags() => GetOrBuildSnapshot().Tags;

    public IReadOnlyList<FeedItem> RecentImages(int limit = 40) =>
        QueryFeed(FeedCategory.Image).Take(limit).ToList();

    public static bool IsImageItem(FeedItem item) => item switch
    {
        CaptureFeedItem cap => cap.Record.CaptureType == CaptureType.Screenshot,
        ClipFeedItem clip => clip.Record.Kind == ClipKind.Image,
        _ => false,
    };

    public static string KindLabel(FeedItem item) => item switch
    {
        CaptureFeedItem cap => cap.Record.CaptureType == CaptureType.Video ? "Video" : "Shot",
        ClipFeedItem clip => clip.Record.Kind.ToString(),
        _ => "Item",
    };

    public string? ResolveImagePath(FeedItem item) => item switch
    {
        CaptureFeedItem cap => File.Exists(cap.Record.FilePath) ? cap.Record.FilePath : null,
        ClipFeedItem clip => File.Exists(payloads.ImagePath(clip.Record.Id))
            ? payloads.ImagePath(clip.Record.Id)
            : clip.Record.FileList.FirstOrDefault(File.Exists),
        _ => null,
    };

    public SKBitmap? LoadImage(FeedItem item)
    {
        var path = ResolveImagePath(item);
        if (path is null) return null;
        try { return ImageCodec.Load(path); }
        catch { return null; }
    }

    public bool CopyItemToClipboard(FeedItem item, bool plainTextOnly = false)
    {
        switch (item)
        {
            case CaptureFeedItem cap:
                if (!File.Exists(cap.Record.FilePath)) return false;
                if (cap.Record.CaptureType == CaptureType.Screenshot)
                {
                    try
                    {
                        using var bmp = ImageCodec.Load(cap.Record.FilePath);
                        return backend.WriteImagePng(ImageCodec.Encode(bmp, ImageFormat.Png));
                    }
                    catch { return backend.WriteFileUris([cap.Record.FilePath]); }
                }
                return backend.WriteFileUris([cap.Record.FilePath]);

            case ClipFeedItem cf:
                store.MarkClipUsed(cf.Record.Id);
                if (cf.Record.Kind == ClipKind.Image)
                {
                    var imgPath = ResolveImagePath(item);
                    if (imgPath is not null)
                    {
                        try
                        {
                            using var bmp = ImageCodec.Load(imgPath);
                            return backend.WriteImagePng(ImageCodec.Encode(bmp, ImageFormat.Png));
                        }
                        catch { }
                    }
                }
                if (cf.Record.Kind == ClipKind.File && cf.Record.FileList.Count > 0)
                    return backend.WriteFileUris(cf.Record.FileList);
                if (!plainTextOnly && cf.Record.Kind == ClipKind.RichText)
                {
                    var reps = payloads.Read(cf.Record.Id);
                    var html = reps.FirstOrDefault(r => r.Format.Contains("html", StringComparison.OrdinalIgnoreCase));
                    if (html is not null)
                        return backend.WriteHtml(System.Text.Encoding.UTF8.GetString(html.Data), cf.Record.PlainText ?? cf.Record.Title);
                }
                return backend.WriteText(cf.Record.PlainText ?? cf.Record.Title);

            default:
                return false;
        }
    }

    public bool CopyItemForAi(FeedItem item)
    {
        if (ClipAiExport.CanCopyAsAiImage(item))
        {
            using var bmp = LoadImage(item);
            if (bmp is null) return false;
            using var resized = ImageCodec.ResizeToMaxEdge(bmp, ClipAiExport.MaxPixel);
            return backend.WriteImagePng(ImageCodec.Encode(resized, ImageFormat.Png));
        }
        return CopyItemAsMarkdown(item);
    }

    public bool CopyItemAsMarkdown(FeedItem item)
    {
        var md = ClipAiExport.Markdown(item, ResolveImagePath(item)) ?? item.Title;
        return backend.WriteText(md);
    }

    public void ToggleFavorite(FeedItem item)
    {
        switch (item)
        {
            case ClipFeedItem c:
                store.SetClipFavorite(c.Record.Id, !c.Record.IsFavorite);
                break;
            case CaptureFeedItem cap:
                store.SetCaptureFavorite(cap.Record.Id, !cap.IsFavorite);
                break;
        }
        Changed?.Invoke();
    }

    public void SetTags(Guid clipId, IEnumerable<string> tags)
    {
        store.SetClipTags(clipId, tags);
        Changed?.Invoke();
    }

    public void SetTags(FeedItem item, IEnumerable<string> tags)
    {
        switch (item)
        {
            case ClipFeedItem c:
                store.SetClipTags(c.Record.Id, tags);
                break;
            case CaptureFeedItem cap:
                store.SetCaptureTags(cap.Record.Id, tags);
                break;
            default:
                return;
        }
        Changed?.Invoke();
    }

    public void Delete(FeedItem item)
    {
        switch (item)
        {
            case ClipFeedItem c:
                store.DeleteClips([c.Record.Id]);
                payloads.Delete(c.Record.Id);
                break;
            case CaptureFeedItem cap:
                store.DeleteCaptures([cap.Record.Id]);
                break;
        }
        Changed?.Invoke();
    }

    public void NotifyFileChanged(string path)
    {
        InvalidateSnapshot();
        Changed?.Invoke();
    }

    public void Prune()
    {
        var cfg = configAccessor();
        var now = DateTimeOffset.UtcNow;
        var maxStorageBytes = cfg.Clipboard.MaxStorageMb > 0 ? cfg.Clipboard.MaxStorageMb * 1024L * 1024L : 0L;
        var deletedIds = store.PruneClips(cfg.Clipboard.MaxCount, cfg.Clipboard.RetentionDays, maxStorageBytes, now);
        foreach (var id in deletedIds) payloads.Delete(id);
        store.PruneCaptures(cfg.History.MaxCount, cfg.History.RetentionDays, now);
    }

    private async Task IndexImageOcrAsync(Guid clipId, byte[] png)
    {
        if (!LinuxOcrEngine.IsAvailable) return;
        await ocrGate.WaitAsync();
        try
        {
            using var bmp = ImageCodec.Decode(png);
            var ocr = await LinuxOcrEngine.RecognizeAsync(bmp);
            if (!string.IsNullOrWhiteSpace(ocr.PlainText))
            {
                store.SetClipOcrText(clipId, ocr.PlainText);
                Changed?.Invoke();
            }
        }
        catch (Exception e)
        {
            Log.Warn($"Background OCR failed for {clipId}: {e.Message}");
        }
        finally
        {
            ocrGate.Release();
        }
    }
}
