using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace SignalDesk.Tests;

/// <summary>
/// Stands in for Google OAuth and the YouTube Data API during tests: code exchange (only "good-yt-code" works;
/// "no-refresh-code" leaves out the refresh token), refresh (the token "revoked-refresh" is refused with invalid_grant),
/// revoke, the signed-in channel, the resumable upload (start + PUT) and videos.list status. Every request is recorded.
/// </summary>
public sealed class FakeYouTube : HttpMessageHandler
{
    public const string Code = "good-yt-code";
    public const string NoRefreshCode = "no-refresh-code";
    public const string FirstAccess = "fake-google-access-1";
    public const string RefreshedAccess = "fake-google-access-2";
    public const string Refresh = "fake-google-refresh-0001";
    public const string Revoked = "revoked-refresh";
    public const string ChannelId = "UCfakeChannel000000000001";
    public const string VideoId = "fakeVid0001";
    public const string Scope = "https://www.googleapis.com/auth/youtube.upload https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/youtube";
    public const string PlaylistId = "PLfakeShorts0001";

    public sealed record Call(string Method, string Host, string Path, string Query, string Body, string? Authorization, long Bytes,
        string? UploadLength);

    public ConcurrentQueue<Call> Calls { get; } = new();
    /// <summary>Day 13: the channel of the Google account that signs in.</summary>
    public string Channel { get; set; } = ChannelId;
    /// <summary>Day 13: how far YouTube is with the last upload.</summary>
    public string Processing { get; set; } = "succeeded";
    /// <summary>Plays the time before November 2026, when YouTube kept uploads of unaudited apps private.</summary>
    public bool ForcePrivate { get; set; }
    /// <summary>What videos.list reports as the privacy (switch it to "public" to play "made public in YouTube Studio").</summary>
    public string PrivacyNow { get; set; } = "private";
    /// <summary>Day 12: the time YouTube Studio was told to make the video public, and its numbers.</summary>
    public string? PublishAt { get; set; }
    public string PublishedAt { get; set; } = "2026-12-20T10:00:00Z";
    public int Views { get; set; } = 120;
    /// <summary>Videos "deleted in YouTube Studio": videos.list no longer finds them.</summary>
    public ConcurrentDictionary<string, bool> Deleted { get; } = new();

    public IEnumerable<Call> UploadStarts => Calls.Where(c => c.Method == "POST" && c.Path == "/upload/youtube/v3/videos");
    public IEnumerable<Call> UploadPuts => Calls.Where(c => c.Method == "PUT" && c.Path == "/upload/session/1");
    /// <summary>Day 13: changes to a video that is already there (videos.update).</summary>
    public IEnumerable<Call> Updates => Calls.Where(c => c.Method == "PUT" && c.Path == "/youtube/v3/videos");
    public IEnumerable<Call> Revokes => Calls.Where(c => c.Path == "/revoke");
    public IEnumerable<Call> Thumbnails => Calls.Where(c => c.Path == "/upload/youtube/v3/thumbnails/set");
    public IEnumerable<Call> PlaylistInserts => Calls.Where(c => c.Method == "POST" && c.Path == "/youtube/v3/playlistItems");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        long bytes = 0;
        var body = "";
        if (request.Content is not null)
        {
            if ((request.Method == HttpMethod.Put && uri.AbsolutePath != "/youtube/v3/videos") || uri.AbsolutePath.EndsWith("/thumbnails/set", StringComparison.Ordinal)) bytes = (await request.Content.ReadAsByteArrayAsync(ct)).LongLength;
            else body = await request.Content.ReadAsStringAsync(ct);
        }
        Calls.Enqueue(new Call(request.Method.Method, uri.Host, uri.AbsolutePath, uri.Query, body, request.Headers.Authorization?.Parameter, bytes,
            request.Headers.TryGetValues("X-Upload-Content-Length", out var len) ? len.First() : null));
        var bearer = request.Headers.Authorization?.Parameter;
        var authorized = bearer is FirstAccess or RefreshedAccess;

        switch (uri.AbsolutePath)
        {
            case "/token" when body.Contains("grant_type=authorization_code", StringComparison.Ordinal):
                if (body.Contains($"code={Code}", StringComparison.Ordinal))
                    return Json(HttpStatusCode.OK, $$"""{"access_token":"{{FirstAccess}}","refresh_token":"{{Refresh}}","expires_in":3599,"scope":"{{Scope}}","token_type":"Bearer"}""");
                if (body.Contains($"code={NoRefreshCode}", StringComparison.Ordinal))
                    return Json(HttpStatusCode.OK, $$"""{"access_token":"{{FirstAccess}}","expires_in":3599,"scope":"{{Scope}}","token_type":"Bearer"}""");
                return Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Malformed auth code."}""");
            case "/token" when body.Contains("grant_type=refresh_token", StringComparison.Ordinal):
                return body.Contains($"refresh_token={Refresh}", StringComparison.Ordinal)
                    ? Json(HttpStatusCode.OK, $$"""{"access_token":"{{RefreshedAccess}}","expires_in":3599,"scope":"{{Scope}}","token_type":"Bearer"}""")
                    : Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""");
            case "/revoke":
                return Json(HttpStatusCode.OK, "{}");
            case "/youtube/v3/channels":
                return authorized
                    ? Json(HttpStatusCode.OK, $$$"""{"items":[{"id":"{{{Channel}}}","snippet":{"title":"Narasimha Test Channel","customUrl":"@narasimha-test"},"statistics":{"subscriberCount":"41","hiddenSubscriberCount":false}}]}""")
                    : Json(HttpStatusCode.Unauthorized, """{"error":{"code":401,"message":"Invalid Credentials","errors":[{"reason":"authError"}]}}""");
            case "/upload/youtube/v3/videos":
                if (!authorized) return Json(HttpStatusCode.Unauthorized, """{"error":{"code":401,"message":"Invalid Credentials"}}""");
                var start = new HttpResponseMessage(HttpStatusCode.OK);
                start.Headers.Location = new Uri($"https://{uri.Host}/upload/session/1");
                return start;
            case "/upload/session/1":
                return authorized
                    ? Json(HttpStatusCode.OK, $$$"""{"id":"{{{VideoId}}}","status":{"uploadStatus":"uploaded","privacyStatus":"{{{Requested()}}}"}}""")
                    : Json(HttpStatusCode.Unauthorized, """{"error":{"code":401,"message":"Invalid Credentials"}}""");
            case "/upload/youtube/v3/thumbnails/set":
                return authorized && uri.Query.Contains("videoId=", StringComparison.Ordinal)
                    ? Json(HttpStatusCode.OK, """{"items":[{"default":{"url":"https://i.ytimg.test/x.jpg"}}]}""")
                    : Json(HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"Forbidden"}}""");
            case "/youtube/v3/playlists":
                return Json(HttpStatusCode.OK, $$$"""{"items":[{"id":"{{{PlaylistId}}}","snippet":{"title":"AI News Shorts"},"contentDetails":{"itemCount":2},"status":{"privacyStatus":"public"}},{"id":"PLother","snippet":{"title":"Case studies"},"contentDetails":{"itemCount":7},"status":{"privacyStatus":"public"}}]}""");
            case "/youtube/v3/playlistItems":
                return authorized
                    ? Json(HttpStatusCode.OK, """{"id":"item1","snippet":{"playlistId":"x"}}""")
                    : Json(HttpStatusCode.Unauthorized, """{"error":{"code":401,"message":"Invalid Credentials"}}""");
            case "/youtube/v3/videos" when uri.Query.Contains("part=processingDetails", StringComparison.Ordinal):
                return Json(HttpStatusCode.OK, $$$"""{"items":[{"id":"{{{VideoId}}}","processingDetails":{"processingStatus":"{{{Processing}}}"}}]}""");
            case "/youtube/v3/videos" when request.Method == HttpMethod.Put:
                if (!body.Contains("publishAt", StringComparison.Ordinal)) PublishAt = null;
                return Json(HttpStatusCode.OK, "{}");
            case "/youtube/v3/videos":
                return uri.Query.Contains(VideoId, StringComparison.Ordinal) && !Deleted.ContainsKey(VideoId)
                    ? Json(HttpStatusCode.OK, $$$"""{"items":[{"id":"{{{VideoId}}}","status":{"uploadStatus":"processed","privacyStatus":"{{{PrivacyNow}}}","containsSyntheticMedia":true{{{(PublishAt is null ? "" : $",\"publishAt\":\"{PublishAt}\"")}}}},"snippet":{"publishedAt":"{{{PublishedAt}}}"},"statistics":{"viewCount":"{{{Views}}}","likeCount":"6"}}]}""")
                    : Json(HttpStatusCode.OK, """{"items":[]}""");
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <summary>The privacy the last upload asked for, as YouTube answers it.</summary>
    private string Requested() => ForcePrivate ? "private" : System.Text.Json.JsonDocument.Parse(UploadStarts.Last().Body).RootElement.GetProperty("status").GetProperty("privacyStatus").GetString()!;

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
