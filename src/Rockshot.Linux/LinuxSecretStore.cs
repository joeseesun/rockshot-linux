/**
 * [INPUT]: 依赖 ProcessRunner、System.Text.Json
 * [OUTPUT]: LinuxSecretStore（GetAsync/SetAsync/DeleteAsync/TryGetCached/Get/Set/Delete，优先 freedesktop secret-tool，带内存槽位缓存与 0600 本地密钥文件回退）
 * [POS]: Linux 凭据存储层，承载翻译 API Key、OAuth 令牌（oauth:<base64>）与云分享密钥，异步执行避免 secret-tool 阻塞 UI 线程。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Rockshot.Linux;

public sealed class LinuxSecretStore
{
    private readonly string fallbackFile;
    private readonly object gate = new();
    private readonly ConcurrentDictionary<string, string?> slotCache = new(StringComparer.Ordinal);

    public LinuxSecretStore(string dataDir)
    {
        fallbackFile = Path.Combine(dataDir, "secrets.json");
    }

    public bool TryGetCached(string slot, out string? value) =>
        slotCache.TryGetValue(slot, out value);

    public async Task<string?> GetAsync(string slot, CancellationToken ct = default)
    {
        if (slotCache.TryGetValue(slot, out var cached))
            return cached;

        if (OperatingSystem.IsLinux() && ProcessRunner.Has("secret-tool"))
        {
            var res = await ProcessRunner.RunAsync(
                "secret-tool",
                ["lookup", "application", "ai.qiaomu.rockshot", "slot", slot],
                timeoutMs: 2000,
                ct: ct).ConfigureAwait(false);
            if (res.ExitCode == 0 && !string.IsNullOrEmpty(res.StdOut))
            {
                var trimmed = res.StdOut.TrimEnd('\r', '\n');
                slotCache[slot] = trimmed;
                return trimmed;
            }
        }

        return await Task.Run(() =>
        {
            lock (gate)
            {
                var map = ReadFallback();
                var found = map.TryGetValue(slot, out var v) ? v : null;
                slotCache[slot] = found;
                return found;
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task SetAsync(string slot, string? value, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(value))
        {
            await DeleteAsync(slot, ct).ConfigureAwait(false);
            return;
        }

        slotCache[slot] = value;

        if (OperatingSystem.IsLinux() && ProcessRunner.Has("secret-tool"))
        {
            var r = await ProcessRunner.RunAsync(
                "secret-tool",
                ["store", "--label", $"Rockshot ({slot})", "application", "ai.qiaomu.rockshot", "slot", slot],
                timeoutMs: 2500,
                stdinBytes: Encoding.UTF8.GetBytes(value),
                ct: ct).ConfigureAwait(false);
            if (r.ExitCode == 0) return;
        }

        await Task.Run(() =>
        {
            lock (gate)
            {
                var map = ReadFallback();
                map[slot] = value;
                WriteFallback(map);
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string slot, CancellationToken ct = default)
    {
        slotCache[slot] = null;

        if (OperatingSystem.IsLinux() && ProcessRunner.Has("secret-tool"))
        {
            _ = await ProcessRunner.RunAsync(
                "secret-tool",
                ["clear", "application", "ai.qiaomu.rockshot", "slot", slot],
                timeoutMs: 2000,
                ct: ct).ConfigureAwait(false);
        }

        await Task.Run(() =>
        {
            lock (gate)
            {
                var map = ReadFallback();
                if (map.Remove(slot)) WriteFallback(map);
            }
        }, ct).ConfigureAwait(false);
    }

    public string? Get(string slot) =>
        slotCache.TryGetValue(slot, out var cached)
            ? cached
            : Task.Run(() => GetAsync(slot)).GetAwaiter().GetResult();

    public void Set(string slot, string? value) =>
        Task.Run(() => SetAsync(slot, value)).GetAwaiter().GetResult();

    public void Delete(string slot) =>
        Task.Run(() => DeleteAsync(slot)).GetAwaiter().GetResult();

    private Dictionary<string, string> ReadFallback()
    {
        if (!File.Exists(fallbackFile)) return new(StringComparer.Ordinal);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(fallbackFile))
                ?? new(StringComparer.Ordinal);
        }
        catch
        {
            return new(StringComparer.Ordinal);
        }
    }

    private void WriteFallback(Dictionary<string, string> map)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fallbackFile)!);
        var tmp = fallbackFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch { }
        }
        File.Move(tmp, fallbackFile, overwrite: true);
    }
}
