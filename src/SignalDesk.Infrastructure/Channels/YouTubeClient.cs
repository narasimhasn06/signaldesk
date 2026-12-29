using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Content;
using SignalDesk.Infrastructure.Integrations;

namespace SignalDesk.Infrastructure.Channels;

public sealed record GoogleTokens(string AccessToken, string? RefreshToken, int ExpiresInSeconds, string Scope);

public sealed record YouTubeChannel(string Id, string Title, string? Handle);

public sealed record YouTubePlaylist(string Id, string Title, int Videos, string? Privacy);

public sealed record YouTubeVideoStatus(bool Found, string? Privacy, string? UploadStatus, DateTime? PublishAt, string? Problem, DateTime? PublishedAt = null);

/// <summary>Day 12: a video's status and public numbers. A number the owner hides (likes) or switched off (comments) is null.</summary>
public sealed record YouTubeVideoNumbers(string Id, string? Privacy, DateTime? PublishAt, DateTime? PublishedAt, long? Views, long? Likes, long? Comments);

/// <summary>Google refused the stored sign-in (revoked, expired after 7 days in Testing, or the password changed).</summary>
public sealed class YouTubeAuthException(string message) : HttpRequestException(message);

/// <summary>
/// The Google and YouTube calls Echo makes: OAuth (code exchange, refresh, revoke), the signed-in channel, a resumable
/// upload of one Short (videos.insert) and reading a video's status back (videos.list). Errors carry Google's message,
/// never a token.
/// </summary>
public sealed class YouTubeClient(IHttpClientFactory http, IOptions<YouTubeOptions> options)
{
    public const string HttpClientName = "youtube";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public YouTubeOptions Options => options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.ClientId) && !string.IsNullOrWhiteSpace(options.Value.ClientSecret);

    /// <summary>
    /// Google's sign-in page. access_type=offline and prompt=consent make Google return a refresh token every time,
    /// also when the account approved SignalDesk before.
    /// </summary>
    public string AuthorizeUrl(string state)
    {
        var o = options.Value;
        var q = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = o.ClientId,
            ["redirect_uri"] = o.RedirectUri,
            ["scope"] = o.Scopes,
            ["state"] = state,
            ["access_type"] = "offline",
            ["prompt"] = "select_account consent",
            ["include_granted_scopes"] = "true",
        };
        return $"{o.AuthBaseUrl.TrimEnd('/')}/o/oauth2/v2/auth?" + string.Join("&", q.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public Task<GoogleTokens> ExchangeCodeAsync(string code, CancellationToken ct) => TokenAsync(new Dictionary<string, string>
    {
        ["grant_type"] = "authorization_code",
        ["code"] = code,
        ["redirect_uri"] = options.Value.RedirectUri,
        ["client_id"] = options.Value.ClientId,
        ["client_secret"] = options.Value.ClientSecret,
    }, "token exchange", ct);

    /// <summary>A fresh access token (about an hour) from the stored refresh token.</summary>
    public async Task<string> RefreshAsync(string refreshToken, CancellationToken ct) => (await TokenAsync(new Dictionary<string, string>
    {
        ["grant_type"] = "refresh_token",
        ["refresh_token"] = refreshToken,
        ["client_id"] = options.Value.ClientId,
        ["client_secret"] = options.Value.ClientSecret,
    }, "token refresh", ct)).AccessToken;

    /// <summary>Tells Google to forget SignalDesk's access (used by Disconnect). Best effort.</summary>
    public async Task<bool> RevokeAsync(string token, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, options.Value.RevokeUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }),
        };
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        return res.IsSuccessStatusCode;
    }

    public async Task<YouTubeChannel> GetChannelAsync(string accessToken, CancellationToken ct)
    {
        using var req = Api(HttpMethod.Get, "/youtube/v3/channels?part=snippet&mine=true", accessToken);
        using var doc = await SendAsync(req, "channel", ct);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.GetArrayLength() == 0)
            throw new HttpRequestException("This Google account has no YouTube channel. Sign in with the account that owns the channel.");
        var item = items[0];
        var snippet = item.GetProperty("snippet");
        return new YouTubeChannel(item.GetProperty("id").GetString() ?? "", Str(snippet, "title") ?? "", Str(snippet, "customUrl"));
    }

    /// <summary>Uploads one video with the resumable protocol (start the session, then send the file). Returns the video id.</summary>
    public Task<(string Id, string? Privacy)> UploadAsync(string accessToken, YouTubeMetadata m, byte[] video, CancellationToken ct) =>
        UploadAsync(accessToken, m, new ByteArrayContent(video), video.Length, "video/mp4", ct);

    /// <summary>The same for a file of any size: it is passed on as it is read, so it never fills the server's memory.</summary>
    public async Task<(string Id, string? Privacy)> UploadAsync(string accessToken, YouTubeMetadata m, HttpContent video, long bytes, string contentType, CancellationToken ct)
    {
        var body = new
        {
            snippet = new
            {
                title = m.Title,
                description = m.Description,
                tags = m.Tags.Count > 0 ? m.Tags : null,
                categoryId = m.CategoryId,
                defaultLanguage = m.Language,
                defaultAudioLanguage = m.Language,
            },
            status = new
            {
                privacyStatus = m.Privacy,
                publishAt = m.PublishAt?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                selfDeclaredMadeForKids = m.MadeForKids,
                containsSyntheticMedia = m.ContainsSyntheticMedia,
                embeddable = true,
            },
        };
        var client = http.CreateClient(HttpClientName);
        client.Timeout = TimeSpan.FromMinutes(30);   // up to 500 MB
        using var start = Api(HttpMethod.Post, "/upload/youtube/v3/videos?uploadType=resumable&part=snippet,status", accessToken);
        start.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        start.Headers.Add("X-Upload-Content-Type", contentType);
        start.Headers.Add("X-Upload-Content-Length", bytes.ToString(CultureInfo.InvariantCulture));
        using var session = await client.SendAsync(start, ct);
        if (!session.IsSuccessStatusCode) throw await ErrorAsync(session, "upload start", ct);
        var location = session.Headers.Location ?? throw new HttpRequestException("YouTube upload start: no upload address came back.");

        using var put = new HttpRequestMessage(HttpMethod.Put, location) { Content = video };
        put.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        put.Content.Headers.ContentLength = bytes;
        put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var res = await client.SendAsync(put, ct);
        if (!res.IsSuccessStatusCode) throw await ErrorAsync(res, "upload", ct);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var id = Str(doc.RootElement, "id") ?? throw new HttpRequestException("YouTube accepted the upload but returned no video id.");
        var privacy = doc.RootElement.TryGetProperty("status", out var st) ? Str(st, "privacyStatus") : null;
        return (id, privacy);
    }

    /// <summary>The video's privacy and processing state as YouTube has it now (1 quota unit).</summary>
    public async Task<YouTubeVideoStatus> GetVideoStatusAsync(string accessToken, string videoId, CancellationToken ct)
    {
        using var req = Api(HttpMethod.Get, $"/youtube/v3/videos?part=status,snippet&id={Uri.EscapeDataString(videoId)}", accessToken);
        using var doc = await SendAsync(req, "video status", ct);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.GetArrayLength() == 0)
            return new YouTubeVideoStatus(false, null, null, null, "YouTube has no video with this id any more (deleted?).");
        var st = items[0].GetProperty("status");
        var problem = Str(st, "rejectionReason") ?? Str(st, "failureReason");
        return new YouTubeVideoStatus(true, Str(st, "privacyStatus"), Str(st, "uploadStatus"), Time(st, "publishAt"), problem,
            items[0].TryGetProperty("snippet", out var sn) ? Time(sn, "publishedAt") : null);
    }

    /// <summary>
    /// Takes the publish time off a waiting video, so it stays private. An update replaces the whole status, so what was set at the upload
    /// (AI label, made for kids, licence...) is read first and sent again.
    /// </summary>
    public async Task StopPublishTimeAsync(string accessToken, string videoId, CancellationToken ct)
    {
        using var get = Api(HttpMethod.Get, $"/youtube/v3/videos?part=status&id={Uri.EscapeDataString(videoId)}", accessToken);
        using var doc = await SendAsync(get, "video status", ct);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.GetArrayLength() == 0) return;   // deleted: nothing can go public
        var status = new Dictionary<string, object> { ["privacyStatus"] = "private" };
        foreach (var keep in new[] { "license", "embeddable", "publicStatsViewable", "selfDeclaredMadeForKids", "containsSyntheticMedia" })
            if (items[0].GetProperty("status").TryGetProperty(keep, out var v)) status[keep] = v.Clone();
        using var put = Api(HttpMethod.Put, "/youtube/v3/videos?part=status", accessToken);
        put.Content = new StringContent(JsonSerializer.Serialize(new { id = videoId, status }, Json), Encoding.UTF8, "application/json");
        using (await SendAsync(put, "video update", ct)) { }
        var now = await GetVideoStatusAsync(accessToken, videoId, ct);
        if (now.PublishAt is not null || now.Privacy == "public") throw new HttpRequestException("YouTube kept the publish time.");
    }

    /// <summary>Day 12: status and statistics of up to 50 videos in one call (1 quota unit). Deleted videos are left out.</summary>
    public async Task<List<YouTubeVideoNumbers>> GetNumbersAsync(string accessToken, IReadOnlyCollection<string> videoIds, CancellationToken ct)
    {
        var list = new List<YouTubeVideoNumbers>();
        foreach (var ids in videoIds.Chunk(50))
        {
            using var req = Api(HttpMethod.Get, $"/youtube/v3/videos?part=status,snippet,statistics&maxResults=50&id={Uri.EscapeDataString(string.Join(",", ids))}", accessToken);
            using var doc = await SendAsync(req, "video numbers", ct);
            if (!doc.RootElement.TryGetProperty("items", out var items)) continue;
            foreach (var v in items.EnumerateArray())
            {
                var st = v.TryGetProperty("status", out var s) ? s : default;
                var sn = v.TryGetProperty("snippet", out var n) ? n : default;
                var stats = v.TryGetProperty("statistics", out var x) ? x : default;
                list.Add(new(Str(v, "id") ?? "", Str(st, "privacyStatus"), Time(st, "publishAt"), Time(sn, "publishedAt"),
                    Number(stats, "viewCount"), Number(stats, "likeCount"), Number(stats, "commentCount")));
            }
        }
        return list;
    }

    /// <summary>Day 13: "processing", "succeeded", "failed" or "terminated"; null when the video isn't there.</summary>
    public async Task<string?> ProcessingAsync(string accessToken, string videoId, CancellationToken ct)
    {
        using var req = Api(HttpMethod.Get, $"/youtube/v3/videos?part=processingDetails&id={Uri.EscapeDataString(videoId)}", accessToken);
        using var doc = await SendAsync(req, "processing", ct);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.GetArrayLength() == 0) return null;
        return items[0].TryGetProperty("processingDetails", out var d) ? Str(d, "processingStatus") ?? "processing" : "processing";
    }

    /// <summary>Day 12: the signed-in channel's subscribers (YouTube rounds large counts), or null when they are hidden.</summary>
    public async Task<long?> SubscribersAsync(string accessToken, CancellationToken ct)
    {
        using var req = Api(HttpMethod.Get, "/youtube/v3/channels?part=statistics&mine=true", accessToken);
        using var doc = await SendAsync(req, "subscribers", ct);
        return doc.RootElement.TryGetProperty("items", out var items) && items.GetArrayLength() > 0 && items[0].TryGetProperty("statistics", out var s)
            && !(s.TryGetProperty("hiddenSubscriberCount", out var h) && h.ValueKind == JsonValueKind.True) ? Number(s, "subscriberCount") : null;
    }

    private static DateTime? Time(JsonElement e, string name) => Str(e, name) is { } s && DateTime.TryParse(s, CultureInfo.InvariantCulture,
        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>YouTube sends its counts as text.</summary>
    private static long? Number(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
        && long.TryParse(v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>Sets the video's custom thumbnail (JPEG or PNG, at most 2 MB; the channel must be allowed custom thumbnails).</summary>
    public async Task SetThumbnailAsync(string accessToken, string videoId, byte[] image, string contentType, CancellationToken ct)
    {
        using var req = Api(HttpMethod.Post, $"/upload/youtube/v3/thumbnails/set?videoId={Uri.EscapeDataString(videoId)}", accessToken);
        req.Content = new ByteArrayContent(image);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var _ = await SendAsync(req, "thumbnail", ct);
    }

    /// <summary>The signed-in channel's playlists (first 50), newest first as YouTube returns them.</summary>
    public async Task<List<YouTubePlaylist>> ListPlaylistsAsync(string accessToken, CancellationToken ct)
    {
        using var req = Api(HttpMethod.Get, "/youtube/v3/playlists?part=snippet,contentDetails,status&mine=true&maxResults=50", accessToken);
        using var doc = await SendAsync(req, "playlists", ct);
        var list = new List<YouTubePlaylist>();
        if (!doc.RootElement.TryGetProperty("items", out var items)) return list;
        foreach (var item in items.EnumerateArray())
        {
            var count = item.TryGetProperty("contentDetails", out var cd) && cd.TryGetProperty("itemCount", out var n) && n.TryGetInt32(out var c) ? c : 0;
            var privacy = item.TryGetProperty("status", out var st) ? Str(st, "privacyStatus") : null;
            list.Add(new YouTubePlaylist(Str(item, "id") ?? "", item.TryGetProperty("snippet", out var sn) ? Str(sn, "title") ?? "" : "", count, privacy));
        }
        return list;
    }

    /// <summary>Adds the video at the end of the playlist (playlistItems.insert; needs the "youtube" scope).</summary>
    public async Task AddToPlaylistAsync(string accessToken, string playlistId, string videoId, CancellationToken ct)
    {
        using var req = Api(HttpMethod.Post, "/youtube/v3/playlistItems?part=snippet", accessToken);
        var body = new { snippet = new { playlistId, resourceId = new { kind = "youtube#video", videoId } } };
        req.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        using var _ = await SendAsync(req, "playlist", ct);
    }

    private HttpRequestMessage Api(HttpMethod method, string pathAndQuery, string accessToken)
    {
        var req = new HttpRequestMessage(method, $"{options.Value.ApiBaseUrl.TrimEnd('/')}{pathAndQuery}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return req;
    }

    private async Task<GoogleTokens> TokenAsync(Dictionary<string, string> form, string what, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, options.Value.TokenUrl) { Content = new FormUrlEncodedContent(form) };
        using var doc = await SendAsync(req, what, ct);
        var r = doc.RootElement;
        return new GoogleTokens(
            Str(r, "access_token") ?? throw new HttpRequestException($"Google {what}: no access_token."),
            Str(r, "refresh_token"),
            r.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var secs) ? secs : 3600,
            Str(r, "scope") ?? "");
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage req, string what, CancellationToken ct)
    {
        using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw await ErrorAsync(res, what, ct);
        var raw = await res.Content.ReadAsStringAsync(ct);
        try { return JsonDocument.Parse(raw); }
        catch (JsonException) { throw new HttpRequestException($"YouTube {what}: the answer was not JSON."); }
    }

    /// <summary>Google's two error shapes: OAuth {"error":"invalid_grant",...} and API {"error":{"message":...,"errors":[{"reason":...}]}}.</summary>
    private static async Task<HttpRequestException> ErrorAsync(HttpResponseMessage res, string what, CancellationToken ct)
    {
        var raw = await res.Content.ReadAsStringAsync(ct);
        string message = raw, reason = "";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var r = doc.RootElement;
            if (r.TryGetProperty("error", out var e))
            {
                if (e.ValueKind == JsonValueKind.String)
                {
                    reason = e.GetString() ?? "";
                    message = Str(r, "error_description") ?? reason;
                }
                else if (e.ValueKind == JsonValueKind.Object)
                {
                    message = Str(e, "message") ?? raw;
                    if (e.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
                        reason = Str(list[0], "reason") ?? "";
                }
            }
        }
        catch (JsonException) { }
        if (message.Length > 300) message = message[..300] + "…";
        if (reason == "invalid_grant")
            return new YouTubeAuthException("Google ended SignalDesk's YouTube access (it lasts 7 days while the Google app is in Testing, or it was revoked): reconnect YouTube in Settings.");
        if (reason is "quotaExceeded" or "uploadLimitExceeded")
            return new HttpRequestException($"YouTube {what}: the daily limit is used up ({reason}). Try again tomorrow.", null, res.StatusCode);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
            return new YouTubeAuthException($"YouTube {what}: Google refused the sign-in ({message}). Reconnect YouTube in Settings.");
        return new HttpRequestException($"YouTube {what}: HTTP {(int)res.StatusCode} {message}{(reason.Length > 0 ? $" ({reason})" : "")}".Trim(), null, res.StatusCode);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
