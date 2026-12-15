/**
 * [INPUT]: 依赖 System.Diagnostics.Process
 * [OUTPUT]: ProcessRunner（Which、Has、RunAsync、RunBytesAsync、ReadStreamChunkAsync、WriteStdinDetachedAsync、WriteStdinDetached、TryRunText、TryRunBytes、TryKill）
 * [POS]: Linux 外部命令边界。一律使用 ArgumentList 防止命令注入，并发排空 stdout/stderr 管道并对子进程继承句柄设超时保护，
 *        保证缺少可选工具或子进程阻塞/驻留后台时平滑降级而不死锁。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Rockshot.Linux;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

public static class ProcessRunner
{
    private const int PostExitPipeDrainMs = 250;
    private static readonly ConcurrentDictionary<string, string?> PathCache = new(StringComparer.Ordinal);

    public static string? Which(string executable) =>
        PathCache.GetOrAdd(executable, static name =>
        {
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full)) return full;
            }
            return null;
        });

    public static bool Has(string executable) => Which(executable) is not null;

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> args,
        int timeoutMs = 10_000,
        byte[]? stdinBytes = null,
        CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdinBytes is not null,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null) return new ProcessResult(-1, "", "failed to start");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);

            var outTask = ReadAllBytesBoundedAsync(proc.StandardOutput.BaseStream, drainCts.Token);
            var errTask = ReadAllBytesBoundedAsync(proc.StandardError.BaseStream, drainCts.Token);

            if (stdinBytes is not null)
            {
                try
                {
                    await proc.StandardInput.BaseStream.WriteAsync(stdinBytes, timeoutCts.Token).ConfigureAwait(false);
                    proc.StandardInput.Close();
                }
                catch (OperationCanceledException)
                {
                    drainCts.Cancel();
                    TryKill(proc);
                    return new ProcessResult(-2, "", "timeout");
                }
                catch (IOException)
                {
                    // Child closed stdin early; collect exit code and stderr below.
                }
            }

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                drainCts.Cancel();
                TryKill(proc);
                return new ProcessResult(-2, "", "timeout");
            }

            var outBytes = await AwaitDrainBoundedAsync(outTask, drainCts, ct).ConfigureAwait(false);
            var errBytes = await AwaitDrainBoundedAsync(errTask, drainCts, ct).ConfigureAwait(false);

            return new ProcessResult(
                proc.ExitCode,
                Encoding.UTF8.GetString(outBytes),
                Encoding.UTF8.GetString(errBytes));
        }
        catch (Exception e)
        {
            return new ProcessResult(-1, "", e.Message);
        }
    }

    /// <summary>
    /// 专供 xclip -i / wl-copy 等会 fork 后台选区守护进程的命令使用：
    /// 不重定向 stdout/stderr 管道避免等待子进程 EOF，并在后台异步写入 stdin 且受超时约束。
    /// </summary>
    public static async Task<bool> WriteStdinDetachedAsync(
        string fileName,
        IEnumerable<string> args,
        byte[] stdinBytes,
        int timeoutMs = 2500,
        CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null) return false;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            try
            {
                await proc.StandardInput.BaseStream.WriteAsync(stdinBytes, timeoutCts.Token).ConfigureAwait(false);
                proc.StandardInput.Close();
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                return proc.ExitCode == 0;
            }
            catch (OperationCanceledException)
            {
                TryKill(proc);
                return false;
            }
        }
        catch
        {
            return false;
        }
    }

    public static bool WriteStdinDetached(string fileName, IEnumerable<string> args, byte[] stdinBytes, int timeoutMs = 2500) =>
        Task.Run(() => WriteStdinDetachedAsync(fileName, args, stdinBytes, timeoutMs)).GetAwaiter().GetResult();

    public static string? TryRunText(string fileName, IEnumerable<string> args, int timeoutMs = 5_000)
    {
        var r = Task.Run(() => RunAsync(fileName, args, timeoutMs)).GetAwaiter().GetResult();
        return r.ExitCode == 0 ? r.StdOut : null;
    }

    public static async Task<byte[]?> RunBytesAsync(
        string fileName,
        IEnumerable<string> args,
        int timeoutMs = 10_000,
        CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);

            var errDrainTask = DrainToNullAsync(proc.StandardError.BaseStream, drainCts.Token);
            var outReadTask = ReadAllBytesBoundedAsync(proc.StandardOutput.BaseStream, drainCts.Token);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                drainCts.Cancel();
                TryKill(proc);
                return null;
            }

            var stdoutBytes = await AwaitDrainBoundedAsync(outReadTask, drainCts, ct).ConfigureAwait(false);
            drainCts.Cancel();
            try { await errDrainTask.WaitAsync(TimeSpan.FromMilliseconds(50)).ConfigureAwait(false); } catch { }

            return proc.ExitCode == 0 ? stdoutBytes : null;
        }
        catch
        {
            return null;
        }
    }

    public static byte[]? TryRunBytes(string fileName, IEnumerable<string> args, int timeoutMs = 10_000) =>
        Task.Run(() => RunBytesAsync(fileName, args, timeoutMs)).GetAwaiter().GetResult();

    /// <summary>
    /// 从不会自行退出的流式进程（如 parec）读取固定字节采样后立即终止子进程。
    /// </summary>
    public static async Task<byte[]?> ReadStreamChunkAsync(
        string fileName,
        IEnumerable<string> args,
        int targetBytes,
        int timeoutMs = 220,
        CancellationToken ct = default)
    {
        if (targetBytes <= 0) return [];
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            _ = DrainToNullAsync(proc.StandardError.BaseStream, timeoutCts.Token);

            var buffer = new byte[targetBytes];
            var total = 0;
            try
            {
                while (total < targetBytes)
                {
                    var read = await proc.StandardOutput.BaseStream
                        .ReadAsync(buffer.AsMemory(total, targetBytes - total), timeoutCts.Token)
                        .ConfigureAwait(false);
                    if (read <= 0) break;
                    total += read;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Return partial sample if any bytes arrived before timeout.
            }
            finally
            {
                TryKill(proc);
            }

            if (total == 0) return null;
            return total == buffer.Length ? buffer : buffer[..total];
        }
        catch
        {
            return null;
        }
    }

    public static void TryKill(Process proc)
    {
        try
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
        }
        catch { }
    }

    private static async Task<byte[]> ReadAllBytesBoundedAsync(Stream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0) break;
                ms.Write(buffer, 0, read);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        return ms.ToArray();
    }

    private static async Task DrainToNullAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (await stream.ReadAsync(buffer, ct).ConfigureAwait(false) > 0) { }
        }
        catch { }
    }

    private static async Task<byte[]> AwaitDrainBoundedAsync(
        Task<byte[]> readTask,
        CancellationTokenSource drainCts,
        CancellationToken outerCt)
    {
        if (readTask.IsCompleted)
            return await readTask.ConfigureAwait(false);
        try
        {
            return await readTask.WaitAsync(TimeSpan.FromMilliseconds(PostExitPipeDrainMs), outerCt).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            drainCts.Cancel();
            return await readTask.ConfigureAwait(false);
        }
    }
}
