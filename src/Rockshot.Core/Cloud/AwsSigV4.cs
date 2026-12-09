/**
 * [INPUT]: 依赖 System.Security.Cryptography
 * [OUTPUT]: AwsSigV4（纯函数 S3/R2 PUT 签名头生成与公开 URL 组装）
 * [POS]: 云分享的纯加密签名层，无网络 IO，便于单元测试验证 S3/Cloudflare R2 SigV4 正确性。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Security.Cryptography;
using System.Text;

namespace Rockshot.Core.Cloud;

public sealed record S3SignedHeaders(
    Uri RequestUri,
    string AmzDate,
    string PayloadSha256,
    string Authorization,
    string PublicUrl);

public static class AwsSigV4
{
    public static S3SignedHeaders SignPut(
        string endpoint,
        string bucket,
        string region,
        string accessKeyId,
        string secretAccessKey,
        string objectKey,
        byte[] payload,
        string contentType,
        string? publicBaseUrl,
        DateTimeOffset utcNow)
    {
        var baseEndpoint = endpoint.Trim().TrimEnd('/');
        if (!baseEndpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !baseEndpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            baseEndpoint = "https://" + baseEndpoint;

        var cleanKey = objectKey.TrimStart('/');
        var encodedKey = string.Join('/', cleanKey.Split('/').Select(Uri.EscapeDataString));
        var canonicalUri = $"/{Uri.EscapeDataString(bucket.Trim())}/{encodedKey}";
        var requestUri = new Uri($"{baseEndpoint}{canonicalUri}");

        var amzDate = utcNow.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'");
        var dateStamp = utcNow.UtcDateTime.ToString("yyyyMMdd");
        var payloadHash = Hex(SHA256.HashData(payload));
        var host = requestUri.IsDefaultPort ? requestUri.Host : $"{requestUri.Host}:{requestUri.Port}";

        var canonicalHeaders = $"content-type:{contentType}\nhost:{host}\nx-amz-content-sha256:{payloadHash}\nx-amz-date:{amzDate}\n";
        const string signedHeaders = "content-type;host;x-amz-content-sha256;x-amz-date";
        var canonicalRequest = $"PUT\n{canonicalUri}\n\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";
        var credentialScope = $"{dateStamp}/{region}/s3/aws4_request";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{credentialScope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)))}";

        var kDate = Hmac(Encoding.UTF8.GetBytes("AWS4" + secretAccessKey), dateStamp);
        var kRegion = Hmac(kDate, region);
        var kService = Hmac(kRegion, "s3");
        var kSigning = Hmac(kService, "aws4_request");
        var signature = Hex(Hmac(kSigning, stringToSign));

        var auth = $"AWS4-HMAC-SHA256 Credential={accessKeyId}/{credentialScope}, SignedHeaders={signedHeaders}, Signature={signature}";
        var publicUrl = string.IsNullOrWhiteSpace(publicBaseUrl)
            ? requestUri.ToString()
            : $"{publicBaseUrl.Trim().TrimEnd('/')}/{encodedKey}";
        return new S3SignedHeaders(requestUri, amzDate, payloadHash, auth, publicUrl);
    }

    private static byte[] Hmac(byte[] key, string data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
}
