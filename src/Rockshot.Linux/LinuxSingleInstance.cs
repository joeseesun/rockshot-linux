/**
 * [INPUT]: 依赖 System.Net.Sockets（UnixDomainSocketEndPoint）
 * [OUTPUT]: LinuxSingleInstance（TryAcquire、Forward、Listen、Dispose）
 * [POS]: Linux 单实例锁与 CLI 参数转发通道。用锁文件 + Unix Domain Socket 替代 Windows Mutex + NamedPipe。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Net.Sockets;
using System.Text;

namespace Rockshot.Linux;

public sealed class LinuxSingleInstance : IDisposable
{
    private readonly string lockPath;
    private readonly string socketPath;
    private FileStream? lockStream;
    private Socket? listener;
    private CancellationTokenSource? cts;
    private bool ownsSocket;

    public LinuxSingleInstance(string? runtimeDir = null)
    {
        var dir = runtimeDir
            ?? Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")
            ?? Path.GetTempPath();
        Directory.CreateDirectory(dir);
        var uid = Environment.UserName.Replace('/', '_');
        lockPath = Path.Combine(dir, $"rockshot-{uid}.lock");
        socketPath = Path.Combine(dir, $"rockshot-{uid}.sock");
    }

    public string SocketPath => socketPath;

    public bool TryAcquire()
    {
        try
        {
            lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            lockStream.SetLength(0);
            var pid = Encoding.UTF8.GetBytes(Environment.ProcessId.ToString());
            lockStream.Write(pid);
            lockStream.Flush();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public bool Forward(string[] args, int timeoutMs = 2000)
    {
        try
        {
            if (!File.Exists(socketPath)) return false;
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            var ar = client.BeginConnect(new UnixDomainSocketEndPoint(socketPath), null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
            client.EndConnect(ar);
            var payload = Encoding.UTF8.GetBytes(string.Join('\n', args));
            client.Send(payload);
            client.Shutdown(SocketShutdown.Send);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Listen(Action<string[]> onArgs)
    {
        try { if (File.Exists(socketPath)) File.Delete(socketPath); } catch { }
        cts = new CancellationTokenSource();
        listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socketPath));
        listener.Listen(8);
        ownsSocket = true;

        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var conn = await listener.AcceptAsync(token);
                    using var ns = new NetworkStream(conn, ownsSocket: false);
                    using var reader = new StreamReader(ns, Encoding.UTF8);
                    var text = await reader.ReadToEndAsync(token);
                    var forwarded = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    onArgs(forwarded);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(250, token).ConfigureAwait(false);
                }
            }
        }, token);
    }

    public void Dispose()
    {
        try { cts?.Cancel(); } catch { }
        try { listener?.Dispose(); } catch { }
        // 只允许真正监听过的实例删除 socket 文件；CLI 转发方（未 Listen）
        // 不能删掉运行中应用正在使用的 socket，否则后续所有命令静默失效。
        try { if (ownsSocket && File.Exists(socketPath)) File.Delete(socketPath); } catch { }
        try { lockStream?.Dispose(); } catch { }
    }
}
