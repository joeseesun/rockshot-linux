/**
 * [INPUT]: 依赖 System.Net.Sockets.TcpListener、System.Net.Http、Rockshot.Linux（LinuxSecretStore/LinuxSystemIntegration）、Rockshot.Core.Translate.TranslationOAuthProtocol
 * [OUTPUT]: TranslationOAuthService（浏览器 PKCE S256 环回授权与令牌串行刷新）
 * [POS]: Linux 浏览器一键授权壳层，严格绑定 127.0.0.1，支持 TokenDance / OpenRouter / Codex / ChatGPT。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Net;
using System.Net.Sockets;
using System.Text;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Translate;
using Rockshot.Linux;

namespace Rockshot.App.Translate;

internal static class TranslationOAuthService
{
    private const string HostIdSlot = "translate:chatgpt_agent_host_id";
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(10);
    private static readonly HttpClient OAuthHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);
    private static LinuxSecretStore? secretStore;
    private static string? fallbackHostId;

    static TranslationOAuthService() => OAuthHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Rockshot-Linux");

    public static void Initialize(LinuxSecretStore secrets) => secretStore = secrets;

    public static async Task<OAuthCompletionResult> SignInWithBrowserAsync(
        TranslationOAuthFlow flow,
        CancellationToken cancellationToken = default)
    {
        var requiredPort = TranslationOAuthProtocol.GetRequiredLoopbackPort(flow);
        var listener = new TcpListener(IPAddress.Loopback, requiredPort);
        try { listener.Start(); }
        catch (SocketException)
        {
            throw new InvalidOperationException(string.Format(L10n.T("translate.oauthPortBusy"), requiredPort));
        }

        try
        {
            var boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            var hostId = flow == TranslationOAuthFlow.ChatGptAccount ? await GetOrCreateAgentHostIdAsync(cancellationToken) : null;
            var session = TranslationOAuthProtocol.CreateSession(flow, boundPort, hostId);
            Log.Info($"Starting OAuth browser sign-in flow={flow} port={boundPort}");
            LinuxSystemIntegration.OpenUrl(session.AuthorizeUrl);

            var callbackUrl = await WaitForCallbackAsync(listener, boundPort, cancellationToken);
            var parsed = TranslationOAuthProtocol.ParseCallbackAndBuildExchange(session, callbackUrl);
            if (!parsed.IsSuccess || parsed.Exchange is null)
                throw MapProtocolError(parsed.ErrorKind, parsed.ErrorDetail);

            var (statusCode, body) = await SendExchangeAsync(parsed.Exchange, cancellationToken);
            if (statusCode is < 200 or >= 300)
                throw new InvalidOperationException(string.Format(L10n.T("translate.oauthExchangeFailed"), statusCode, TranslationOAuthProtocol.ExtractErrorDetail(body)));

            var completed = TranslationOAuthProtocol.CompleteExchange(parsed.Exchange, body);
            if (!completed.IsSuccess)
                throw MapProtocolError(completed.ErrorKind, completed.ErrorDetail);
            return completed;
        }
        finally
        {
            try { listener.Stop(); } catch { }
        }
    }

    public static async Task<OAuthAccountCredentials> GetFreshAccountCredentialsAsync(
        string? storedKey,
        CancellationToken cancellationToken = default)
    {
        var credentials = TranslationOAuthProtocol.TryDecodeCredentials(storedKey)
            ?? throw new InvalidOperationException(L10n.T("translate.oauthExpired"));
        if (!TranslationOAuthProtocol.NeedsRefresh(credentials)) return credentials;

        await RefreshLock.WaitAsync(cancellationToken);
        try
        {
            if (TranslationOAuthProtocol.TryDecodeCredentials(await TranslationService.GetApiKeyAsync(cancellationToken)) is { } latest
                && latest.Kind == credentials.Kind && !TranslationOAuthProtocol.NeedsRefresh(latest))
                return latest;

            var spec = TranslationOAuthProtocol.BuildRefreshRequest(credentials);
            var (statusCode, body) = await SendExchangeAsync(spec, cancellationToken);
            if (statusCode is 400 or 401)
                throw new InvalidOperationException(L10n.T("translate.oauthExpired"));
            if (statusCode is < 200 or >= 300)
                throw new InvalidOperationException(string.Format(L10n.T("translate.oauthExchangeFailed"), statusCode, TranslationOAuthProtocol.ExtractErrorDetail(body)));

            var refreshed = TranslationOAuthProtocol.ParseRefreshResponse(credentials, body)
                ?? throw new InvalidOperationException(L10n.T("translate.oauthExpired"));
            await TranslationService.SetApiKeyAsync(TranslationOAuthProtocol.EncodeCredentials(refreshed), cancellationToken);
            return refreshed;
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    private static async Task<string> WaitForCallbackAsync(TcpListener listener, int boundPort, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(SignInTimeout);
        await using var reg = timeoutCts.Token.Register(() => { try { listener.Stop(); } catch { } });

        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(timeoutCts.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                if (timeoutCts.IsCancellationRequested) throw new InvalidOperationException(L10n.T("translate.oauthTimeout"));
                throw;
            }

            using (client)
            {
                await using var stream = client.GetStream();
                var target = await ReadRequestTargetAsync(stream, timeoutCts.Token);
                if (!TranslationOAuthProtocol.IsCallbackRequestTarget(target))
                {
                    var nf = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    try { await stream.WriteAsync(nf, CancellationToken.None); } catch { }
                    continue;
                }
                var doneText = WebUtility.HtmlEncode(L10n.T("translate.oauthBrowserDone"));
                var html = $"<!doctype html><meta charset=\"utf-8\"><title>Rockshot</title><body style=\"font:15px system-ui,sans-serif;display:grid;place-items:center;height:90vh;color:#222\"><p>{doneText}</p></body>";
                var htmlBytes = Encoding.UTF8.GetBytes(html);
                var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {htmlBytes.Length}\r\nConnection: close\r\n\r\n");
                try { await stream.WriteAsync(header, CancellationToken.None); await stream.WriteAsync(htmlBytes, CancellationToken.None); } catch { }
                return $"http://127.0.0.1:{boundPort}{target}";
            }
        }
    }

    private static async Task<string> ReadRequestTargetAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[8192];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), token);
            if (read <= 0) break;
            total += read;
            if (buffer.AsSpan(0, total).IndexOf((byte)'\n') >= 0) break;
        }
        if (total <= 0) return "/";
        var first = Encoding.UTF8.GetString(buffer, 0, total).Split('\n')[0].TrimEnd('\r');
        var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[1] : "/";
    }

    private static async Task<(int StatusCode, string Body)> SendExchangeAsync(OAuthHttpExchangeSpec spec, CancellationToken token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, spec.TokenUrl);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Content = spec.PayloadKind == OAuthExchangePayloadKind.Json
            ? new StringContent(spec.JsonBody ?? "{}", Encoding.UTF8, "application/json")
            : new FormUrlEncodedContent(spec.FormFields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));
        using var resp = await OAuthHttp.SendAsync(req, token);
        return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(token));
    }

    private static InvalidOperationException MapProtocolError(OAuthErrorKind kind, string? detail) => kind switch
    {
        OAuthErrorKind.StateMismatch => new InvalidOperationException(L10n.T("translate.oauthStateMismatch")),
        OAuthErrorKind.MissingDirectPlanScope => new InvalidOperationException(L10n.T("translate.oauthNoDirectPlan")),
        _ => new InvalidOperationException(!string.IsNullOrWhiteSpace(detail) ? detail : L10n.T("translate.oauthIncomplete")),
    };

    private static async Task<string> GetOrCreateAgentHostIdAsync(CancellationToken ct)
    {
        var existing = secretStore is not null ? await secretStore.GetAsync(HostIdSlot, ct) : null;
        if (!string.IsNullOrWhiteSpace(existing) && existing.StartsWith("urn:uuid:", StringComparison.Ordinal))
            return existing;
        var generated = fallbackHostId ??= $"urn:uuid:{Guid.NewGuid():D}";
        if (secretStore is not null)
            await secretStore.SetAsync(HostIdSlot, generated, ct);
        return generated;
    }
}
