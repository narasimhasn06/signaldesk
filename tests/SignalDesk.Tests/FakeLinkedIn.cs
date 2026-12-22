using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace SignalDesk.Tests;

/// <summary>
/// Stands in for LinkedIn during tests: the OAuth code exchange (only the code "good-code" works), OpenID userinfo,
/// the Posts API (201 with the post URN in x-restli-id) and comments. Every request is recorded.
/// </summary>
public sealed class FakeLinkedIn : HttpMessageHandler
{
    public const string Token = "fake-linkedin-access-token-0001";
    public const string Code = "good-code";
    public const string MemberSub = "fake-member-1";
    public const string PostUrn = "urn:li:share:7000000000000000001";

    public sealed record Call(string Method, string Path, string Body, string? Version, string? Authorization);

    public ConcurrentQueue<Call> Calls { get; } = new();

    public IEnumerable<Call> Posts => Calls.Where(c => c.Method == "POST" && c.Path == "/rest/posts");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var path = request.RequestUri!.AbsolutePath;
        Calls.Enqueue(new Call(request.Method.Method, path, body,
            request.Headers.TryGetValues("LinkedIn-Version", out var v) ? v.First() : null,
            request.Headers.Authorization?.ToString()));

        if (path == "/oauth/v2/accessToken")
            return body.Contains($"code={Code}", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, $$"""{"access_token":"{{Token}}","expires_in":5184000,"scope":"openid,profile,w_member_social"}""")
                : Json(HttpStatusCode.BadRequest, """{"error":"invalid_request","error_description":"Unable to retrieve access token: authorization code not found"}""");

        var authorized = request.Headers.Authorization?.Parameter == Token;
        if (path == "/v2/userinfo")
            return authorized
                ? Json(HttpStatusCode.OK, $$"""{"sub":"{{MemberSub}}","name":"Narasimha Test","given_name":"Narasimha"}""")
                : Json(HttpStatusCode.Unauthorized, """{"message":"Invalid access token"}""");

        if (path == "/rest/posts")
        {
            if (!authorized) return Json(HttpStatusCode.Unauthorized, """{"message":"Invalid access token","status":401}""");
            var res = new HttpResponseMessage(HttpStatusCode.Created);
            res.Headers.Add("x-restli-id", PostUrn);
            return res;
        }

        if (path.StartsWith("/rest/socialActions/", StringComparison.Ordinal))
        {
            var res = new HttpResponseMessage(HttpStatusCode.Created);
            res.Headers.Add("x-restli-id", "urn:li:comment:(urn:li:activity:1,2)");
            return res;
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
