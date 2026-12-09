/**
 * [INPUT]: 依赖 Rockshot.Linux.LinuxClipboardBackend、Clipboard/ClipLibrary、Rockshot.Core.Config.RockshotConfig
 * [OUTPUT]: ClipboardMonitor（后台剪贴板变更监测、自写防重入、暂停/30 分钟定时暂停/忽略下一次）
 * [POS]: 负责将外部复制行为送入 ClipLibrary，支持手动暂停、定时恢复与连续收集模式。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.App.Infrastructure;
using Rockshot.Core.Config;
using Rockshot.Linux;

namespace Rockshot.App.Clipboard;

internal sealed class ClipboardMonitor : IDisposable
{
    public static readonly TimeSpan TimedPauseDuration = TimeSpan.FromMinutes(30);

    private readonly LinuxClipboardBackend backend;
    private readonly ClipLibrary library;
    private readonly Func<RockshotConfig> configAccessor;
    private CancellationTokenSource? cts;
    private string? lastHash;
    private DateTimeOffset? pausedUntil;
    private bool paused;
    private bool ignoreNext;
    private bool collectMode;
    private DateTimeOffset suppressUntil = DateTimeOffset.MinValue;

    public event Action? PauseStateChanged;
    public event Action<Core.Clips.ClipRecord>? CollectedItem;

    public ClipboardMonitor(LinuxClipboardBackend backend, ClipLibrary library, Func<RockshotConfig> configAccessor)
    {
        this.backend = backend;
        this.library = library;
        this.configAccessor = configAccessor;
    }

    public bool Paused
    {
        get => paused || (pausedUntil is { } u && DateTimeOffset.UtcNow < u);
        set
        {
            paused = value;
            if (!value) pausedUntil = null;
            PauseStateChanged?.Invoke();
        }
    }

    public int RemainingPauseMinutes =>
        pausedUntil is { } u && u > DateTimeOffset.UtcNow
            ? Math.Max(1, (int)Math.Ceiling((u - DateTimeOffset.UtcNow).TotalMinutes))
            : 0;

    public bool CollectMode
    {
        get => collectMode;
        set => collectMode = value;
    }

    public void PauseFor(TimeSpan duration)
    {
        paused = false;
        pausedUntil = DateTimeOffset.UtcNow + duration;
        PauseStateChanged?.Invoke();
    }

    public void IgnoreNext() => ignoreNext = true;

    public void SuppressSelfWrite(int milliseconds = 900) =>
        suppressUntil = DateTimeOffset.UtcNow.AddMilliseconds(milliseconds);

    public void Start()
    {
        if (cts is not null) return;
        cts = new CancellationTokenSource();
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (pausedUntil is { } u && DateTimeOffset.UtcNow >= u)
                    {
                        pausedUntil = null;
                        PauseStateChanged?.Invoke();
                    }
                    if (!Paused && DateTimeOffset.UtcNow >= suppressUntil)
                    {
                        var snap = backend.TryReadSnapshot();
                        if (snap is not null && !snap.IsEmpty)
                        {
                            var hash = snap.ContentHash();
                            if (!string.Equals(hash, lastHash, StringComparison.Ordinal))
                            {
                                lastHash = hash;
                                if (ignoreNext)
                                {
                                    ignoreNext = false;
                                }
                                else if (configAccessor().Clipboard.Enabled || collectMode)
                                {
                                    var rec = library.Ingest(snap, forceCollect: collectMode);
                                    if (rec is not null && collectMode)
                                        CollectedItem?.Invoke(rec);
                                }
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    Log.Warn($"Clipboard poll error: {e.Message}");
                }
                try { await Task.Delay(550, token); } catch (OperationCanceledException) { break; }
            }
        }, token);
    }

    public void Dispose()
    {
        try { cts?.Cancel(); } catch { }
        cts?.Dispose();
        cts = null;
    }
}
