using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Integrations;

namespace SignalDesk.Infrastructure.Channels;

public sealed record LinkedInToken(string AccessToken, int ExpiresInSeconds, string Scope);

public sealed record LinkedInMember(string Sub, string Name)
{
    /// <summary>The author URN the Posts API wants.</summary>
    public string Urn => $"urn:li:person:{Sub}";
}

/// <summary>
/// The LinkedIn calls Echo makes: the OAuth code exchange, who the member is (OpenID Connect userinfo), a text post as
/// that member (Posts API) and a comment on it. Errors carry LinkedIn's message but never the token.
/// </summary>
public sealed class LinkedInClient(IHttpClientFactory http, IOptions<LinkedInOptions> options)
{
    public const string HttpClientName = "linkedin";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.ClientId) && !string.IsNullOrWhiteSpace(options.Value.ClientSecret);

    public string AuthorizeUrl(string state)
    {
        var o = options.Value;
        var q = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = o.ClientId,
            ["redirect_uri"] = o.RedirectUri,
            ["state"] = state,
            ["scope"] = o.Scopes,
        };
        return $"{o.AuthBaseUrl.TrimEnd('/')}/oauth/v2/authorization?" +
               string.Join("&", q.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<LinkedInToken> ExchangeCodeAsync(string code, CancellationToken ct)
    {
        var o = options.Value;
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{o.AuthBaseUrl.TrimEnd('/')}/oauth/v2/accessToken")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = o.RedirectUri,
                ["client_id"] = o.ClientId,
                ["client_secret"] = o.ClientSecret,
            }),
        };
        using var doc = await SendAsync(req, "token exchange", ct);
        var root = doc.RootElement;
        return new LinkedInToken(
            root.GetProperty("access_token").GetString() ?? throw new HttpRequestException("LinkedIn token exchange: no access_token"),
            root.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var secs) ? secs : 60 * 24 * 3600,
            root.TryGetProperty("scope", out var s) ? s.GetString() ?? "" : "");
    }

    public async Task<LinkedInMember> GetMemberAsync(string token, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{options.Value.ApiBaseUrl.TrimEnd('/')}/v2/userinfo");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var doc = await SendAsync(req, "userinfo", ct);
        var root = doc.RootElement;
        var sub = root.TryGetProperty("sub", out var s) ? s.GetString() : null;
        if (string.IsNullOrEmpty(sub)) throw new HttpRequestException("LinkedIn userinfo: no member id (is \"Sign In with LinkedIn using OpenID Connect\" added to the app?)");
        var name = root.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        return new LinkedInMember(sub, name);
    }

    /// <summary>A public text post as the member. <paramref name="commentary"/> must already be little-text escaped. Returns the post URN.</summary>
    public async Task<string> CreatePostAsync(string token, string authorUrn, string commentary, CancellationToken ct)
    {
        using var req = Rest(HttpMethod.Post, "/rest/posts", token, new
        {
            author = authorUrn,
            commentary,
            visibility = "PUBLIC",
            distribution = new { feedDistribution = "MAIN_FEED", targetEntities = Array.Empty<object>(), thirdPartyDistributionChannels = Array.Empty<object>() },
            lifecycleState = "PUBLISHED",
            isReshareDisabledByAuthor = false,
        });
        var client = http.CreateClient(HttpClientName);
        using var res = await client.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw await ErrorAsync(res, "post", ct);
        var urn = Header(res, "x-restli-id") ?? Header(res, "x-linkedin-id");
        if (string.IsNullOrEmpty(urn))
        {
            var raw = await res.Content.ReadAsStringAsync(ct);
            try { using var doc = JsonDocument.Parse(raw); urn = doc.RootElement.TryGetProperty("id", out var id) ? id.GetString() : null; }
            catch (JsonException) { }
        }
        return urn ?? throw new HttpRequestException("LinkedIn accepted the post but returned no id.");
    }

    /// <summary>A comment by the member on a post (used for the source links when they go in the first comment).</summary>
    public async Task<string?> CreateCommentAsync(string token, string actorUrn, string postUrn, string text, CancellationToken ct)
    {
        using var req = Rest(HttpMethod.Post, $"/rest/socialActions/{Uri.EscapeDataString(postUrn)}/comments", token, new
        {
            actor = actorUrn,
            @object = postUrn,
            message = new { text },
        });
        var client = http.CreateClient(HttpClientName);
        using var res = await client.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw await ErrorAsync(res, "comment", ct);
        return Header(res, "x-restli-id");
    }

    /// <summary>The public link to a post.</summary>
    public static string PostUrl(string urn) => $"https://www.linkedin.com/feed/update/{urn}/";

    private HttpRequestMessage Rest(HttpMethod method, string path, string token, object body)
    {
        var o = options.Value;
        var req = new HttpRequestMessage(method, $"{o.ApiBaseUrl.TrimEnd('/')}{path}") { Content = JsonContent.Create(body, options: Json) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Add("LinkedIn-Version", o.ApiVersion);
        req.Headers.Add("X-Restli-Protocol-Version", "2.0.0");
        return req;
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage req, string what, CancellationToken ct)
    {
        var client = http.CreateClient(HttpClientName);
        using var res = await client.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw await ErrorAsync(res, what, ct);
        var raw = await res.Content.ReadAsStringAsync(ct);
        try { return JsonDocument.Parse(raw); }
        catch (JsonException) { throw new HttpRequestException($"LinkedIn {what}: the answer was not JSON."); }
    }

    private static async Task<HttpRequestException> ErrorAsync(HttpResponseMessage res, string what, CancellationToken ct)
    {
        var raw = await res.Content.ReadAsStringAsync(ct);
        var message = raw;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var r = doc.RootElement;
            message = r.TryGetProperty("message", out var m) ? m.GetString() ?? raw
                : r.TryGetProperty("error_description", out var d) ? d.GetString() ?? raw
                : r.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? raw
                : raw;
        }
        catch (JsonException) { }
        if (message.Length > 300) message = message[..300] + "…";
        return new HttpRequestException($"LinkedIn {what}: HTTP {(int)res.StatusCode} {message}".Trim(), null, res.StatusCode);
    }

    private static string? Header(HttpResponseMessage res, string name) =>
        res.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;
}
