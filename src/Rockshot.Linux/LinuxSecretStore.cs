/**
 * [INPUT]: 依赖 ProcessRunner、System.Text.Json
 * [OUTPUT]: LinuxSecretStore（Get/Set/Delete，优先 freedesktop secret-tool，回退 0600 本地密钥文件）
 * [POS]: Linux 凭据存储层，承载翻译 API Key、OAuth 令牌（oauth:<base64>）与云分享密钥，与 config.toml 隔离。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text;
using System.Text.Json;

namespace Rockshot.Linux;

public sealed class LinuxSecretStore
{
    private readonly string fallbackFile;
    private readonly object gate = new();

    public LinuxSecretStore(string dataDir)
    {
        fallbackFile = Path.Combine(dataDir, "secrets.json");
    }

    public string? Get(string slot)
    {
        if (OperatingSystem.IsLinux() && ProcessRunner.Has("secret-tool"))
        {
            var val = ProcessRunner.TryRunText("secret-tool", ["lookup", "application", "ai.qiaomu.rockshot", "slot", slot], 2000);
            if (!string.IsNullOrEmpty(val)) return val.TrimEnd('\r', '\n');
        }
        lock (gate)
        {
            var map = ReadFallback();
            return map.TryGetValue(slot, out var v) ? v : null;
        }
    }

    public void Set(string slot, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            Delete(slot);
            return;
        }
        if (OperatingSystem.IsLinux() && ProcessRunner.Has("secret-tool"))
        {
            var r = ProcessRunner.RunAsync(
                "secret-tool",
                ["store", "--label", $"Rockshot ({slot})", "application", "ai.qiaomu.rockshot", "slot", slot],
                timeoutMs: 2500,
                stdinBytes: Encoding.UTF8.GetBytes(value)).GetAwaiter().GetResult();
            if (r.ExitCode == 0) return;
        }
        lock (gate)
        {
            var map = ReadFallback();
            map[slot] = value;
            WriteFallback(map);
        }
    }

    public void Delete(string slot)
    {
        if (OperatingSystem.IsLinux() && ProcessRunner.Has("secret-tool"))
            _ = ProcessRunner.TryRunText("secret-tool", ["clear", "application", "ai.qiaomu.rockshot", "slot", slot], 2000);
        lock (gate)
        {
            var map = ReadFallback();
            if (map.Remove(slot)) WriteFallback(map);
        }
    }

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
