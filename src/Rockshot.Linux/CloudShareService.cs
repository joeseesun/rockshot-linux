/**
 * [INPUT]: 依赖 Rockshot.Core.Cloud.AwsSigV4、Rockshot.Core.Config.RockshotConfig.CloudSection、LinuxSecretStore
 * [OUTPUT]: CloudShareService（UploadAsync，支持 S3/R2、WebDAV、Imgbb、Custom HTTP）
 * [POS]: 跨平台云分享上传服务，上传图片/录屏并返回可复制的公开链接。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Rockshot.Core.Cloud;
using Rockshot.Core.Config;

namespace Rockshot.Linux;

public sealed record CloudUploadResult(bool Ok, string? Url, string? Error);

public sealed class CloudShareService
{
    public const string SecretSlot = "cloud:secret";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    private readonly LinuxSecretStore secrets;

    public CloudShareService(LinuxSecretStore secrets) => this.secrets = secrets;

    public async Task<CloudUploadResult> UploadAsync(
        string filePath,
        RockshotConfig.CloudSection cfg,
        CancellationToken ct = default)
    {
        if (!File.Exists(filePath)) return new CloudUploadResult(false, null, "File not found.");
        var provider = (cfg.Provider ?? "none").Trim().ToLowerInvariant();
        if (provider == "none" || provider.Length == 0)
            return new CloudUploadResult(false, null, "Cloud provider is not configured.");

        var bytes = await File.ReadAllBytesAsync(filePath, ct);
        var fileName = Path.GetFileName(filePath);
        var contentType = MimeFor(fileName);
        var secret = await secrets.GetAsync(SecretSlot, ct).ConfigureAwait(false) ?? "";

        try
        {
            return provider switch
            {
                "s3" => await UploadS3Async(bytes, fileName, contentType, cfg, secret, ct),
                "webdav" => await UploadWebDavAsync(bytes, fileName, contentType, cfg, secret, ct),
                "imgbb" => await UploadImgbbAsync(bytes, fileName, secret, ct),
                "custom" => await UploadCustomAsync(bytes, fileName, contentType, cfg, secret, ct),
                _ => new CloudUploadResult(false, null, $"Unsupported cloud provider: {provider}"),
            };
        }
        catch (Exception e)
        {
            return new CloudUploadResult(false, null, e.Message);
        }
    }

    private static async Task<CloudUploadResult> UploadS3Async(
        byte[] bytes, string fileName, string contentType,
        RockshotConfig.CloudSection cfg, string secretKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.Endpoint) || string.IsNullOrWhiteSpace(cfg.Bucket) || string.IsNullOrWhiteSpace(cfg.AccessKeyId) || string.IsNullOrWhiteSpace(secretKey))
            return new CloudUploadResult(false, null, "S3/R2 endpoint, bucket, access key, and secret key are required.");

        var key = $"rockshot/{DateTime.UtcNow:yyyy/MM}/{fileName}";
        var signed = AwsSigV4.SignPut(
            cfg.Endpoint, cfg.Bucket,
            string.IsNullOrWhiteSpace(cfg.Region) ? "auto" : cfg.Region,
            cfg.AccessKeyId, secretKey, key, bytes, contentType, cfg.PublicBaseUrl, DateTimeOffset.UtcNow);

        using var req = new HttpRequestMessage(HttpMethod.Put, signed.RequestUri)
        {
            Content = new ByteArrayContent(bytes),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        req.Headers.TryAddWithoutValidation("x-amz-date", signed.AmzDate);
        req.Headers.TryAddWithoutValidation("x-amz-content-sha256", signed.PayloadSha256);
        req.Headers.TryAddWithoutValidation("Authorization", signed.Authorization);

        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
            return new CloudUploadResult(false, null, $"HTTP {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync(ct)}");
        return new CloudUploadResult(true, signed.PublicUrl, null);
    }

    private static async Task<CloudUploadResult> UploadWebDavAsync(
        byte[] bytes, string fileName, string contentType,
        RockshotConfig.CloudSection cfg, string password, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.WebDavUrl))
            return new CloudUploadResult(false, null, "WebDAV URL is required.");

        var target = $"{cfg.WebDavUrl.TrimEnd('/')}/{Uri.EscapeDataString(fileName)}";
        using var req = new HttpRequestMessage(HttpMethod.Put, target) { Content = new ByteArrayContent(bytes) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        if (!string.IsNullOrWhiteSpace(cfg.WebDavUser))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{cfg.WebDavUser}:{password}"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
            return new CloudUploadResult(false, null, $"WebDAV HTTP {(int)resp.StatusCode}");
        var url = string.IsNullOrWhiteSpace(cfg.PublicBaseUrl)
            ? target
            : $"{cfg.PublicBaseUrl.TrimEnd('/')}/{Uri.EscapeDataString(fileName)}";
        return new CloudUploadResult(true, url, null);
    }

    private static async Task<CloudUploadResult> UploadImgbbAsync(byte[] bytes, string fileName, string apiKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return new CloudUploadResult(false, null, "Imgbb API key is required.");
        using var form = new MultipartFormDataContent
        {
            { new StringContent(Convert.ToBase64String(bytes)), "image" },
            { new StringContent(Path.GetFileNameWithoutExtension(fileName)), "name" },
        };
        using var resp = await Http.PostAsync($"https://api.imgbb.com/1/upload?key={Uri.EscapeDataString(apiKey)}", form, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) return new CloudUploadResult(false, null, $"Imgbb HTTP {(int)resp.StatusCode}");
        var url = ExtractJsonPath(body, "data.url");
        return url is not null ? new CloudUploadResult(true, url, null) : new CloudUploadResult(false, null, "Imgbb response missing data.url");
    }

    private static async Task<CloudUploadResult> UploadCustomAsync(
        byte[] bytes, string fileName, string contentType,
        RockshotConfig.CloudSection cfg, string bearerToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.CustomUploadUrl))
            return new CloudUploadResult(false, null, "Custom upload URL is required.");

        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(fileContent, string.IsNullOrWhiteSpace(cfg.CustomFieldName) ? "file" : cfg.CustomFieldName, fileName);

        using var req = new HttpRequestMessage(HttpMethod.Post, cfg.CustomUploadUrl) { Content = form };
        if (!string.IsNullOrWhiteSpace(bearerToken))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

        using var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) return new CloudUploadResult(false, null, $"Custom HTTP {(int)resp.StatusCode}");
        var url = ExtractJsonPath(body, string.IsNullOrWhiteSpace(cfg.CustomUrlJsonPath) ? "url" : cfg.CustomUrlJsonPath)
            ?? (Uri.TryCreate(body.Trim(), UriKind.Absolute, out _) ? body.Trim() : null);
        return url is not null ? new CloudUploadResult(true, url, null) : new CloudUploadResult(false, null, "Response did not contain URL.");
    }

    public static string? ExtractJsonPath(string json, string dottedPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var cur = doc.RootElement;
            foreach (var part in dottedPath.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(part, out cur))
                    return null;
            }
            return cur.ValueKind == JsonValueKind.String ? cur.GetString() : cur.ToString();
        }
        catch { return null; }
    }

    private static string MimeFor(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".mp4" => "video/mp4",
        _ => "image/png",
    };
}
