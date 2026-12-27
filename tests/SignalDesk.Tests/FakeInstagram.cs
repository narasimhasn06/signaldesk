using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Web;

namespace SignalDesk.Tests;

/// <summary>
/// Stands in for the Instagram Graph API (graph.facebook.test/v25.0) during tests: the account, the publishing limit,
/// REELS containers (IN_PROGRESS on the first status read, then FINISHED; a caption with "FAILME" ends in ERROR),
/// media_publish and the permalink. Only <see cref="Token"/> is accepted (anything else gets code 190). Every request is recorded.
/// </summary>
public sealed class FakeInstagram : HttpMessageHandler
{
    public const string Token = "fake-ig-system-user-token-0001";
    public const string UserId = "17841400000000001";
    /// <summary>Day 13: a second account the same token covers.</summary>
    public const string SecondId = "17841400000000002";
    /// <summary>A token typed in for one workspace; it covers the second account only.</summary>
    public const string OwnToken = "fake-ig-own-token-0002";
    public const string Username = "narasimha.test";
    public const string MediaId = "18050000000000001";
    public const string Permalink = "https://www.instagram.com/reel/FAKEreel01/";

    public sealed record Call(string Method, string Path, string Query, Dictionary<string, string> Form, string? Authorization);

    public ConcurrentQueue<Call> Calls { get; } = new();
    /// <summary>Posts already published in the last 24 hours (set to 100 to play "limit reached").</summary>
    public int QuotaUsed { get; set; }
    /// <summary>Plays a suspended account: the token works, but the account is gone (what happened on 25 Dec 2026).</summary>
    public bool AccountGone { get; set; }
    /// <summary>Day 12: whether the token has instagram_manage_insights.</summary>
    public bool Insights { get; set; } = true;
    private readonly ConcurrentDictionary<string, int> reads = new();
    private readonly ConcurrentDictionary<string, bool> failing = new();
    private int containers;

    public IEnumerable<Call> Containers => Calls.Where(c => c.Method == "POST" && c.Path == $"/v25.0/{UserId}/media");
    public IEnumerable<Call> Publishes => Calls.Where(c => c.Method == "POST" && c.Path == $"/v25.0/{UserId}/media_publish");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        var form = new Dictionary<string, string>();
        if (request.Content is not null)
        {
            var parsed = HttpUtility.ParseQueryString(await request.Content.ReadAsStringAsync(ct));
            foreach (var k in parsed.AllKeys) if (k is not null) form[k] = parsed[k]!;
        }
        var bearer = request.Headers.Authorization?.Parameter;
        Calls.Enqueue(new Call(request.Method.Method, uri.AbsolutePath, uri.Query, form, bearer));
        if (bearer != Token && bearer != OwnToken)
            return Json(HttpStatusCode.BadRequest, """{"error":{"message":"Invalid OAuth access token - Cannot parse access token","type":"OAuthException","code":190}}""");

        var path = uri.AbsolutePath;
        if (path == "/v25.0/me/assigned_instagram_accounts")
            return Json(HttpStatusCode.OK, $$$"""{"data":[{{{(bearer == Token ? $"{{\"id\":\"{UserId}\"}}," : "")}}}{"id":"{{{SecondId}}}"}]}""");
        if (request.Method == HttpMethod.Get && path == $"/v25.0/{SecondId}")
            return Json(HttpStatusCode.OK, $$"""{"id":"{{SecondId}}","username":"yesteroops.test","name":"YesterOops","media_count":5,"followers_count":7}""");
        if (bearer == OwnToken && path.StartsWith($"/v25.0/{UserId}", StringComparison.Ordinal))
            return Json(HttpStatusCode.BadRequest, """{"error":{"message":"Unsupported get request. Object does not exist","code":100,"error_subcode":33}}""");
        path = path.Replace(SecondId, UserId, StringComparison.Ordinal);
        if (AccountGone && path.StartsWith($"/v25.0/{UserId}", StringComparison.Ordinal))
            return Json(HttpStatusCode.BadRequest, """{"error":{"message":"Unsupported get request. Object does not exist","code":100,"error_subcode":33}}""");
        if (request.Method == HttpMethod.Get && path == $"/v25.0/{UserId}")
            return Json(HttpStatusCode.OK, $$"""{"id":"{{UserId}}","username":"{{Username}}","name":"Narasimha Test","media_count":2,"followers_count":19}""");
        if (request.Method == HttpMethod.Get && path == $"/v25.0/{UserId}/content_publishing_limit")
            return Json(HttpStatusCode.OK, $$$"""{"data":[{"quota_usage":{{{QuotaUsed}}},"config":{"quota_total":100,"quota_duration":86400}}]}""");
        if (request.Method == HttpMethod.Post && path == $"/v25.0/{UserId}/media")
        {
            if (form.GetValueOrDefault("media_type") != "REELS" || !form.ContainsKey("video_url"))
                return Json(HttpStatusCode.BadRequest, """{"error":{"message":"Invalid parameter","code":100}}""");
            var id = $"cont{Interlocked.Increment(ref containers):D4}";
            if (form.GetValueOrDefault("caption")?.Contains("FAILME", StringComparison.Ordinal) == true) failing[id] = true;
            return Json(HttpStatusCode.OK, $$"""{"id":"{{id}}"}""");
        }
        if (request.Method == HttpMethod.Get && path.StartsWith("/v25.0/cont", StringComparison.Ordinal))
        {
            var id = path["/v25.0/".Length..];
            var n = reads.AddOrUpdate(id, 1, (_, v) => v + 1);
            if (failing.ContainsKey(id))
                return Json(HttpStatusCode.OK, """{"status_code":"ERROR","status":"Error: Media upload has failed with error code 2207026"}""");
            return Json(HttpStatusCode.OK, n == 1 ? """{"status_code":"IN_PROGRESS","status":"In Progress"}""" : """{"status_code":"FINISHED","status":"Finished"}""");
        }
        if (request.Method == HttpMethod.Post && path == $"/v25.0/{UserId}/media_publish")
            return Json(HttpStatusCode.OK, $$"""{"id":"{{MediaId}}"}""");
        if (request.Method == HttpMethod.Get && path == $"/v25.0/{MediaId}")
            return Json(HttpStatusCode.OK, $$"""{"permalink":"{{Permalink}}","shortcode":"FAKEreel01","id":"{{MediaId}}","like_count":9,"comments_count":1}""");
        if (request.Method == HttpMethod.Get && path == $"/v25.0/{MediaId}/insights")
            return Insights
                ? Json(HttpStatusCode.OK, """{"data":[{"name":"views","period":"lifetime","values":[{"value":300}]},{"name":"reach","period":"lifetime","values":[{"value":250}]},{"name":"shares","period":"lifetime","values":[]},{"name":"saved","period":"lifetime","values":[{"value":4}]}]}""")
                : Json(HttpStatusCode.BadRequest, """{"error":{"message":"(#10) Application does not have permission for this action","type":"OAuthException","code":10}}""");
        return Json(HttpStatusCode.NotFound, """{"error":{"message":"Unsupported get request.","code":100}}""");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
