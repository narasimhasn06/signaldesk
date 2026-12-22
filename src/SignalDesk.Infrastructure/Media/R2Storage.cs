using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Integrations;

namespace SignalDesk.Infrastructure.Media;

/// <summary>Where render files go. Cloudflare R2 in the app, an in-memory store in tests.</summary>
public interface IMediaStorage
{
    bool IsConfigured { get; }
    /// <summary>Stores the file and returns its public URL.</summary>
    Task<string> PutAsync(string key, byte[] content, string contentType, CancellationToken ct);
    /// <summary>Day 7: reads a stored file back (the composer needs the render's files on disk).</summary>
    Task<byte[]> GetAsync(string key, CancellationToken ct);
}

/// <summary>
/// Uploads to Cloudflare R2 through its S3 API with an AWS Signature V4 PUT (no SDK: R2 rejects the newer SDKs'
/// default checksums). Files are read back from R2_PUBLIC_BASE_URL.
/// </summary>
public sealed class R2Storage(IHttpClientFactory http, IOptions<R2Options> options, TimeProvider clock) : IMediaStorage
{
    public const string HttpClientName = "r2";

    public bool IsConfigured
    {
        get
        {
            var o = options.Value;
            return !string.IsNullOrWhiteSpace(o.AccountId) && !string.IsNullOrWhiteSpace(o.AccessKeyId)
                && !string.IsNullOrWhiteSpace(o.SecretAccessKey) && !string.IsNullOrWhiteSpace(o.PublicBaseUrl);
        }
    }

    public async Task<string> PutAsync(string key, byte[] content, string contentType, CancellationToken ct)
    {
        var o = options.Value;
        if (!IsConfigured) throw new ProviderException("Cloudflare R2 is not set up: R2_ACCOUNT_ID, R2_ACCESS_KEY_ID, R2_SECRET_ACCESS_KEY, R2_PUBLIC_BASE_URL.", 400);
        var host = $"{o.AccountId}.r2.cloudflarestorage.com";
        var path = "/" + Encode(o.Bucket) + "/" + string.Join("/", key.Split('/').Select(Encode));
        using var req = new HttpRequestMessage(HttpMethod.Put, $"https://{host}{path}") { Content = new ByteArrayContent(content) };
        req.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType);   // keeps "; charset=utf-8"
        foreach (var (name, value) in Sign("PUT", host, path, content, o.AccessKeyId, o.SecretAccessKey, clock.GetUtcNow().UtcDateTime))
            req.Headers.TryAddWithoutValidation(name, value);

        var client = http.CreateClient(HttpClientName);
        using var res = await client.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            throw new ProviderException($"R2 upload of {key} failed: HTTP {(int)res.StatusCode} {(body.Length > 200 ? body[..200] : body)}", (int)res.StatusCode);
        }
        return $"{o.PublicBaseUrl.TrimEnd('/')}/{key}";
    }

    public async Task<byte[]> GetAsync(string key, CancellationToken ct)
    {
        var o = options.Value;
        if (!IsConfigured) throw new ProviderException("Cloudflare R2 is not set up.", 400);
        var host = $"{o.AccountId}.r2.cloudflarestorage.com";
        var path = "/" + Encode(o.Bucket) + "/" + string.Join("/", key.Split('/').Select(Encode));
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://{host}{path}");
        foreach (var (name, value) in Sign("GET", host, path, [], o.AccessKeyId, o.SecretAccessKey, clock.GetUtcNow().UtcDateTime))
            req.Headers.TryAddWithoutValidation(name, value);
        var client = http.CreateClient(HttpClientName);
        using var res = await client.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
            throw new ProviderException($"R2 download of {key} failed: HTTP {(int)res.StatusCode}", (int)res.StatusCode);
        return await res.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>The x-amz-* and Authorization headers of an S3 SigV4 request (region "auto", service "s3").</summary>
    public static List<(string Name, string Value)> Sign(string method, string host, string path, byte[] payload,
        string accessKey, string secretKey, DateTime utcNow)
    {
        var amzDate = utcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = amzDate[..8];
        var payloadHash = Hex(SHA256.HashData(payload));
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";
        var canonical = $"{method}\n{path}\n\nhost:{host}\nx-amz-content-sha256:{payloadHash}\nx-amz-date:{amzDate}\n\n{signedHeaders}\n{payloadHash}";
        var scope = $"{day}/auto/s3/aws4_request";
        var toSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var kDate = Hmac(Encoding.UTF8.GetBytes("AWS4" + secretKey), day);
        var kSigning = Hmac(Hmac(Hmac(kDate, "auto"), "s3"), "aws4_request");
        var signature = Hex(Hmac(kSigning, toSign));
        return
        [
            ("x-amz-date", amzDate),
            ("x-amz-content-sha256", payloadHash),
            ("Authorization", $"AWS4-HMAC-SHA256 Credential={accessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}"),
        ];
    }

    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    /// <summary>RFC 3986 encoding of one path segment, as SigV4 wants it.</summary>
    private static string Encode(string segment)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(segment))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~') sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}
