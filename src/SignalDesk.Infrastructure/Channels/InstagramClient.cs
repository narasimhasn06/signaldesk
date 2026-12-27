using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Integrations;

namespace SignalDesk.Infrastructure.Channels;

public sealed record InstagramAccount(string Id, string Username, string? Name, int? MediaCount);

public sealed record InstagramLimit(int Used, int Total);

public sealed record InstagramContainer(string Status, string? Detail);

public sealed record InstagramReel(string VideoUrl, string Caption, string? CoverUrl, bool ShareToFeed, bool AiGenerated);

/// <summary>Meta refused the token (code 190: expired, revoked, or the system user lost the account).</summary>
public sealed class InstagramAuthException(string message) : HttpRequestException(message);

/// <summary>Day 12: the token works, but it wasn't given the permission this call needs.</summary>
public sealed class InstagramPermissionException(string message) : HttpRequestException(message, null, HttpStatusCode.Forbidden);

/// <summary>
/// Day 10: the Instagram Graph API calls Echo makes, on graph.facebook.com with the system-user token of the "API setup
/// with Unified login" app: the account, the 24-hour publishing limit, a REELS container (video_url, caption, cover_url,
/// share_to_feed, is_ai_generated), its status, media_publish and the permalink. Errors carry Meta's message, never the token.
/// </summary>
public sealed class InstagramClient(IHttpClientFactory http, IOptions<InstagramOptions> options)
{
    public const string HttpClientName = "instagram";

    public InstagramOptions Options => options.Value;

    public bool IsConfigured => options.Value.IsConfigured;

    private string Url(string path, string? fields = null)
    {
        var o = options.Value;
        var url = $"{o.GraphBaseUrl.TrimEnd('/')}/{o.GraphVersion.Trim('/')}/{path.TrimStart('/')}";
        return fields is null ? url : $"{url}?fields={Uri.EscapeDataString(fields)}";
    }

    public async Task<InstagramAccount> GetAccountAsync(string token, string igUserId, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, Url(igUserId, "id,username,name,media_count"), token, null, ct);
        var r = doc.RootElement;
        return new InstagramAccount(Str(r, "id") ?? igUserId, Str(r, "username") ?? "", Str(r, "name"),
            r.TryGetProperty("media_count", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : null);
    }

    /// <summary>Day 13: the ids of every Instagram account this system-user token may use (one token covers all accounts shared with it).</summary>
    public async Task<List<string>> AssignedAccountsAsync(string token, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, Url("me/assigned_instagram_accounts", "id"), token, null, ct);
        return doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
            ? [.. data.EnumerateArray().Select(a => Str(a, "id")).OfType<string>().Distinct().Take(20)] : [];
    }

    /// <summary>Posts published through the API in the last 24 hours, and the allowance (100 for most accounts).</summary>
    public async Task<InstagramLimit> PublishingLimitAsync(string token, string igUserId, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, Url($"{igUserId}/content_publishing_limit", "quota_usage,config"), token, null, ct);
        var used = 0;
        var total = 100;
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0)
        {
            var first = data[0];
            if (first.TryGetProperty("quota_usage", out var u) && u.ValueKind == JsonValueKind.Number) used = u.GetInt32();
            if (first.TryGetProperty("config", out var c) && c.TryGetProperty("quota_total", out var t) && t.ValueKind == JsonValueKind.Number) total = t.GetInt32();
        }
        return new InstagramLimit(used, total);
    }

    /// <summary>Step 1: a REELS container. Meta fetches the video (and cover) itself, then processes it.</summary>
    public async Task<string> CreateReelAsync(string token, string igUserId, InstagramReel reel, CancellationToken ct)
    {
        var form = new Dictionary<string, string>
        {
            ["media_type"] = "REELS",
            ["video_url"] = reel.VideoUrl,
            ["caption"] = reel.Caption,
            ["share_to_feed"] = reel.ShareToFeed ? "true" : "false",
        };
        if (!string.IsNullOrEmpty(reel.CoverUrl)) form["cover_url"] = reel.CoverUrl;
        if (reel.AiGenerated) form["is_ai_generated"] = "true";
        using var doc = await SendAsync(HttpMethod.Post, Url($"{igUserId}/media"), token, form, ct);
        return Str(doc.RootElement, "id") ?? throw new HttpRequestException("Instagram created no container (no id in its answer).");
    }

    public async Task<InstagramContainer> ContainerStatusAsync(string token, string containerId, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, Url(containerId, "status_code,status"), token, null, ct);
        return new InstagramContainer(Str(doc.RootElement, "status_code") ?? "IN_PROGRESS", Str(doc.RootElement, "status"));
    }

    /// <summary>Step 2: publishes a FINISHED container; returns the media id.</summary>
    public async Task<string> PublishAsync(string token, string igUserId, string containerId, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Post, Url($"{igUserId}/media_publish"), token,
            new Dictionary<string, string> { ["creation_id"] = containerId }, ct);
        return Str(doc.RootElement, "id") ?? throw new HttpRequestException("Instagram published nothing (no media id in its answer).");
    }

    public async Task<string?> PermalinkAsync(string token, string mediaId, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, Url(mediaId, "permalink,shortcode"), token, null, ct);
        return Str(doc.RootElement, "permalink")
            ?? (Str(doc.RootElement, "shortcode") is { Length: > 0 } code ? $"https://www.instagram.com/reel/{code}/" : null);
    }

    /// <summary>Day 12: likes and comments; these need no extra permission. A hidden like count comes back as null.</summary>
    public async Task<(long? Likes, long? Comments)> CountsAsync(string token, string mediaId, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, Url(mediaId, "like_count,comments_count"), token, null, ct);
        return (Long(doc.RootElement, "like_count"), Long(doc.RootElement, "comments_count"));
    }

    /// <summary>
    /// Day 12: views, reach, shares and saves. The token needs instagram_manage_insights; without it Meta refuses with code 10 or 200.
    /// The numbers can be up to 48 hours behind; one that isn't there yet is left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, long>> InsightsAsync(string token, string mediaId, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, $"{Url($"{mediaId}/insights")}?metric=views,reach,shares,saved", token, null, ct);
        var result = new Dictionary<string, long>();
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return result;
        foreach (var m in data.EnumerateArray())
            if (Str(m, "name") is { } name && m.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Array && values.GetArrayLength() > 0
                && Long(values[0], "value") is { } n) result[name] = n;
        return result;
    }

    public async Task<long?> FollowersAsync(string token, string igUserId, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, Url(igUserId, "followers_count"), token, null, ct);
        return Long(doc.RootElement, "followers_count");
    }

    private static long? Long(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    private async Task<JsonDocument> SendAsync(HttpMethod method, string url, string token, Dictionary<string, string>? form, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (form is not null) req.Content = new FormUrlEncodedContent(form);
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        JsonDocument? doc = null;
        try { doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body); }
        catch (JsonException) { /* not JSON: reported below */ }
        if (res.IsSuccessStatusCode && doc is not null && !doc.RootElement.TryGetProperty("error", out _)) return doc;

        var (message, code) = ErrorOf(doc, res.StatusCode);
        doc?.Dispose();
        if (code == 190 || res.StatusCode == HttpStatusCode.Unauthorized)
            throw new InstagramAuthException($"Instagram refused the access token ({message}). Make a new system-user token in Meta Business settings, put it in .env, then reconnect Instagram.");
        // 10 and 200-299: the token lacks a permission for this call.
        if (code is 10 or (>= 200 and < 300)) throw new InstagramPermissionException($"Instagram said: {message}");
        throw new HttpRequestException($"Instagram said: {message}", null, res.StatusCode);
    }

    private static (string Message, int? Code) ErrorOf(JsonDocument? doc, HttpStatusCode status)
    {
        if (doc is not null && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
        {
            var msg = Str(e, "error_user_msg") ?? Str(e, "message") ?? "unknown error";
            int? code = e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : null;
            var sub = e.TryGetProperty("error_subcode", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32().ToString(CultureInfo.InvariantCulture) : null;
            return ($"{msg}{(code is null ? "" : $" (code {code}{(sub is null ? "" : $"/{sub}")})")}", code);
        }
        return ($"HTTP {(int)status}", null);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;
}
