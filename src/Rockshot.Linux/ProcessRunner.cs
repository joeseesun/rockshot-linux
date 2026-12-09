/**
 * [INPUT]: 依赖 System.Diagnostics.Process
 * [OUTPUT]: ProcessRunner（Which、TryRunText、TryRunBytes、RunAsync、StartBackground）
 * [POS]: Linux 外部命令边界。一律使用 ArgumentList 防止命令注入，带超时与错误吞并，
 *        保证缺少可选工具（如 grim/xclip/tesseract/ffmpeg）时平滑降级而不崩溃。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Rockshot.Linux;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

public static class ProcessRunner
{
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

            if (stdinBytes is not null)
            {
                await proc.StandardInput.BaseStream.WriteAsync(stdinBytes, ct).ConfigureAwait(false);
                proc.StandardInput.Close();
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeoutMs);
            var outTask = proc.StandardOutput.ReadToEndAsync(linked.Token);
            var errTask = proc.StandardError.ReadToEndAsync(linked.Token);

            try
            {
                await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKill(proc);
                return new ProcessResult(-2, "", "timeout");
            }

            string stdOut = "", stdErr = "";
            try
            {
                stdOut = await outTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
                stdErr = await errTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            }
            catch { }

            return new ProcessResult(proc.ExitCode, stdOut, stdErr);
        }
        catch (Exception e)
        {
            return new ProcessResult(-1, "", e.Message);
        }
    }

    /// <summary>
    /// 专供 xclip -i / wl-copy 等会 fork 后台选区守护进程的命令使用：
    /// 不重定向 stdout/stderr 管道，避免子进程继承句柄导致等待 EOF 永久阻塞。
    /// </summary>
    public static bool WriteStdinDetached(string fileName, IEnumerable<string> args, byte[] stdinBytes, int timeoutMs = 2500)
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

            proc.StandardInput.BaseStream.Write(stdinBytes, 0, stdinBytes.Length);
            proc.StandardInput.Close();

            if (!proc.WaitForExit(timeoutMs))
            {
                TryKill(proc);
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static string? TryRunText(string fileName, IEnumerable<string> args, int timeoutMs = 5_000)
    {
        var r = RunAsync(fileName, args, timeoutMs).GetAwaiter().GetResult();
        return r.ExitCode == 0 ? r.StdOut : null;
    }

    public static byte[]? TryRunBytes(string fileName, IEnumerable<string> args, int timeoutMs = 10_000)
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

            using var ms = new MemoryStream();
            var copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms);
            if (!proc.WaitForExit(timeoutMs))
            {
                TryKill(proc);
                return null;
            }
            copyTask.GetAwaiter().GetResult();
            return proc.ExitCode == 0 ? ms.ToArray() : null;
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
}
