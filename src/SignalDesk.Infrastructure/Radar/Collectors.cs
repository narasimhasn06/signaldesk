using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Radar;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Core.Trust;
using SignalDesk.Infrastructure.Research;

namespace SignalDesk.Infrastructure.Radar;

/// <summary>What a collector gets for one source in one shift.</summary>
public sealed record CollectContext(Workspace Workspace, BrandProfile? Profile, DateTime NowUtc, FetchCache Cache);

/// <summary>Reads one kind of source. Throwing marks only that source as failed; the shift goes on.</summary>
public interface INewsCollector
{
    SourceKind Kind { get; }
    Task<IReadOnlyList<CollectedItem>> CollectAsync(Source source, CollectContext context, CancellationToken ct);
}

/// <summary>The source was not run (for example no API key). Logged as "skipped", not as a failure.</summary>
public sealed class SourceSkippedException(string reason) : Exception(reason);

/// <summary>
/// Downloads text over HTTP once per shift run: when the n8n run covers three workspaces with the same feeds,
/// each feed is fetched only once. Only successful answers are kept.
/// </summary>
public sealed class FetchCache(IHttpClientFactory http)
{
    private readonly ConcurrentDictionary<string, string> _texts = new(StringComparer.Ordinal);

    public async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        if (_texts.TryGetValue(url, out var cached)) return cached;
        var client = http.CreateClient(RadarOptions.HttpClient);
        using var res = await client.GetAsync(url, HttpCompletionOption.ResponseContentRead, ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)res.StatusCode} {res.ReasonPhrase} from {new Uri(url).Host}", null, res.StatusCode);
        var text = await res.Content.ReadAsStringAsync(ct);
        _texts.TryAdd(url, text);
        return text;
    }
}

public sealed class RssCollector(IOptions<RadarOptions> options) : INewsCollector
{
    public SourceKind Kind => SourceKind.Rss;

    public async Task<IReadOnlyList<CollectedItem>> CollectAsync(Source source, CollectContext context, CancellationToken ct)
    {
        var xml = await context.Cache.GetStringAsync(source.Url, ct);
        return FeedParser.Parse(xml, options.Value.MaxItemsPerSource);
    }
}

/// <summary>Hacker News top stories (official API), read in parallel; the AI keyword filter runs in the shift.</summary>
public sealed class HackerNewsCollector(IOptions<RadarOptions> options) : INewsCollector
{
    public SourceKind Kind => SourceKind.HackerNews;
    private const string ItemUrl = "https://hacker-news.firebaseio.com/v0/item/{0}.json";

    public async Task<IReadOnlyList<CollectedItem>> CollectAsync(Source source, CollectContext context, CancellationToken ct)
    {
        var ids = JsonSerializer.Deserialize<long[]>(await context.Cache.GetStringAsync(source.Url, ct)) ?? [];
        var top = ids.Take(options.Value.HackerNewsTopStories).ToArray();
        var results = new ConcurrentBag<(int Rank, CollectedItem Item)>();

        await Parallel.ForEachAsync(top.Select((id, rank) => (id, rank)), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (x, token) =>
            {
                try
                {
                    var json = await context.Cache.GetStringAsync(string.Format(CultureInfo.InvariantCulture, ItemUrl, x.id), token);
                    using var doc = JsonDocument.Parse(json);
                    var e = doc.RootElement;
                    if (e.ValueKind != JsonValueKind.Object || Str(e, "type") != "story" || e.TryGetProperty("dead", out _) || e.TryGetProperty("deleted", out _)) return;
                    var title = Str(e, "title");
                    if (string.IsNullOrWhiteSpace(title)) return;
                    var discussion = $"https://news.ycombinator.com/item?id={x.id}";
                    var url = Str(e, "url") is { Length: > 0 } u ? u : discussion;
                    var score = e.TryGetProperty("score", out var s) && s.TryGetInt32(out var sv) ? sv : 0;
                    var comments = e.TryGetProperty("descendants", out var d) && d.TryGetInt32(out var dv) ? dv : 0;
                    DateTime? time = e.TryGetProperty("time", out var t) && t.TryGetInt64(out var unix)
                        ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime : null;
                    results.Add((x.rank, new CollectedItem(title, $"{score} points, {comments} comments on Hacker News: {discussion}", url, time)));
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !token.IsCancellationRequested)
                {
                    // one story that fails to load is skipped
                }
            });

        return results.OrderBy(r => r.Rank).Select(r => r.Item).ToList();
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>New repositories with an AI topic, most stars first (GitHub search API; it has no trending API).</summary>
public sealed class GitHubTrendingCollector : INewsCollector
{
    public SourceKind Kind => SourceKind.GitHubTrending;

    public async Task<IReadOnlyList<CollectedItem>> CollectAsync(Source source, CollectContext context, CancellationToken ct)
    {
        var since = context.NowUtc.AddDays(-2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var url = source.Url.Replace(SourceCatalog.GitHubSince, since, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(await context.Cache.GetStringAsync(url, ct));
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return [];

        var list = new List<CollectedItem>();
        foreach (var r in items.EnumerateArray())
        {
            var name = r.TryGetProperty("full_name", out var n) ? n.GetString() : null;
            var html = r.TryGetProperty("html_url", out var h) ? h.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(html)) continue;
            // Copies with a borrowed name and almost empty projects are made by the dozen: they are no news.
            if (GitHubProjects.Read(r) is { } facts && RepositoryTrust.IsJunk(facts)) continue;
            var description = r.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            var stars = r.TryGetProperty("stargazers_count", out var s) && s.TryGetInt32(out var sv) ? sv : 0;
            var language = r.TryGetProperty("language", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
            DateTime? created = r.TryGetProperty("created_at", out var c) && c.TryGetDateTime(out var cv) ? cv.ToUniversalTime() : null;
            var title = string.IsNullOrWhiteSpace(description) ? $"New on GitHub: {name}" : $"{name}: {description}";
            var summary = $"{stars:N0} stars{(language is null ? "" : $" · {language}")} · new repository on GitHub";
            list.Add(new CollectedItem(title, summary, html, created));
        }
        return list;
    }
}

/// <summary>
/// One Gemini call with Google Search grounding: "the most important AI developments of the last 48 hours for this
/// audience". Only stories whose link matches a real grounding source are kept (GroundedSearchMatcher).
/// </summary>
/// <summary>One grounded sentence of Gemini's answer and the grounding sources (by index) that back it.</summary>
public sealed record GroundingSupport(string Text, int[] ChunkIndices);

/// <summary>Gemini's answer: text, grounding source links (in chunk order) and supports.</summary>
public sealed record GeminiAnswer(string Text, List<string> GroundingUris, List<GroundingSupport> Supports)
{
    public int SourceCount => GroundingUris.Count(u => u.Length > 0);
}

public sealed partial class GroundedSearchCollector(IHttpClientFactory http, IOptions<AiOptions> ai,
    IOptions<RadarOptions> radar) : INewsCollector
{
    public SourceKind Kind => SourceKind.GroundedSearch;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<CollectedItem>> CollectAsync(Source source, CollectContext context, CancellationToken ct)
    {
        var gemini = ai.Value.Gemini;
        if (string.IsNullOrWhiteSpace(gemini.ApiKey)) throw new SourceSkippedException("GEMINI_API_KEY is not set");

        var audience = string.IsNullOrWhiteSpace(context.Profile?.Audience) ? "software developers and founders" : context.Profile!.Audience;
        var hours = radar.Value.MaxAgeHours;
        var since = context.NowUtc.AddHours(-hours).ToString("d MMMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture);
        var topic = $"the most important AI news published since {since} (the last {hours} hours) that matters to {audience}: " +
                    "model and tool releases, developer platform changes, research with practical impact and major AI company news";

        // 1st try: structured JSON. Gemini sometimes answers a "JSON only" request from memory without searching,
        // so a 2nd try asks in plain prose, the form that reliably triggers Google Search.
        var jsonPrompt =
            $"Use Google Search to find {topic}. Search first; do not answer from memory. Find 8 to 12 different stories.\n" +
            "Then reply with a JSON array only: objects with the keys \"title\", \"summary\" (at most 2 sentences), " +
            "\"url\" (the link of the article or announcement you found) and \"published\" (ISO 8601 date, or null).";
        var prosePrompt =
            $"Search Google for {topic}. List 8 to 12 different stories, one per line, as: the headline, then one sentence on why it matters. " +
            "Name the company each time.";

        var answer = await AskAsync(gemini, jsonPrompt, ct);
        if (answer.SourceCount == 0) answer = await AskAsync(gemini, prosePrompt, ct);
        if (answer.SourceCount == 0)
            throw new InvalidOperationException($"Gemini ({gemini.Model}) answered twice without Google Search sources. Is billing on for the key's project?");

        var resolved = await ResolveAsync(http, answer.GroundingUris, ct);
        var stories = GroundedSearchMatcher.Match(ParseStories(answer.Text), [.. resolved.Values]);
        return stories.Count > 0 ? stories : FromSupports(answer, resolved);
    }

    private async Task<GeminiAnswer> AskAsync(GeminiOptions gemini, string prompt, CancellationToken ct)
    {
        var body = new
        {
            contents = new[] { new { parts = new[] { new { text = prompt } } } },
            tools = new[] { new { google_search = new { } } },
        };
        var client = http.CreateClient(RadarOptions.GeminiClient);
        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(gemini.Model)}:generateContent")
        {
            Content = JsonContent.Create(body, options: Json),
        };
        req.Headers.Add("x-goog-api-key", gemini.ApiKey);
        using var res = await client.SendAsync(req, ct);
        var raw = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"Gemini HTTP {(int)res.StatusCode}: {GeminiError(raw)}", null, res.StatusCode);
        using (var doc = JsonDocument.Parse(raw)) Echo.WorkMeter.Gemini(doc.RootElement, search: true);
        return ReadAnswer(raw);
    }

    /// <summary>The answer text, grounding source links and grounding supports from a generateContent response.</summary>
    public static GeminiAnswer ReadAnswer(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        var text = new System.Text.StringBuilder();
        var uris = new List<string>();
        var supports = new List<GroundingSupport>();
        if (doc.RootElement.TryGetProperty("candidates", out var cands) && cands.ValueKind == JsonValueKind.Array && cands.GetArrayLength() > 0)
        {
            var cand = cands[0];
            if (cand.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
                foreach (var p in parts.EnumerateArray())
                    if (p.TryGetProperty("text", out var t)) text.Append(t.GetString());
            if (cand.TryGetProperty("groundingMetadata", out var gm))
            {
                if (gm.TryGetProperty("groundingChunks", out var chunks))
                    foreach (var c in chunks.EnumerateArray())
                        uris.Add(c.TryGetProperty("web", out var web) && web.TryGetProperty("uri", out var u) ? u.GetString() ?? "" : "");
                if (gm.TryGetProperty("groundingSupports", out var sup))
                    foreach (var s in sup.EnumerateArray())
                    {
                        var segment = s.TryGetProperty("segment", out var seg) && seg.TryGetProperty("text", out var st) ? st.GetString() ?? "" : "";
                        var indices = s.TryGetProperty("groundingChunkIndices", out var idx) && idx.ValueKind == JsonValueKind.Array
                            ? idx.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Number).Select(i => i.GetInt32()).ToArray()
                            : Array.Empty<int>();
                        if (segment.Length > 0 && indices.Length > 0) supports.Add(new GroundingSupport(segment, indices));
                    }
            }
        }
        // Chunk positions are kept (supports point at them by index), so a chunk without a link stays as "".
        return new GeminiAnswer(text.ToString(), uris, supports);
    }

    /// <summary>
    /// When the answer has no usable JSON, each grounded sentence becomes a story with the real link Google Search
    /// gave for it. One story per link.
    /// </summary>
    public static IReadOnlyList<CollectedItem> FromSupports(GeminiAnswer answer, IReadOnlyDictionary<string, string> resolved)
    {
        var items = new List<CollectedItem>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in answer.Supports)
        {
            var text = LeadingMarks().Replace(FeedParser.CleanText(s.Text.Replace("**", "", StringComparison.Ordinal)), "").Trim();
            if (text.Length < 15) continue;
            foreach (var i in s.ChunkIndices)
            {
                if (i < 0 || i >= answer.GroundingUris.Count) continue;
                if (!resolved.TryGetValue(answer.GroundingUris[i], out var url)) continue;
                var canon = UrlCanonicalizer.Canonicalize(url);
                if (canon is null || !used.Add(canon)) continue;
                var cut = text.Length <= 160 ? text.Length : Math.Max(text.LastIndexOf(' ', 157), 100);
                var title = cut >= text.Length ? text : text[..cut].TrimEnd(',', ';', ':', ' ') + "…";
                items.Add(new CollectedItem(title, text, url, null));
                break;
            }
        }
        return items;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(?:[-*•]+|\d+[.)])\s*")]
    private static partial System.Text.RegularExpressions.Regex LeadingMarks();

    /// <summary>Reads the JSON array from the answer, ignoring code fences and any text around it.</summary>
    public static List<CollectedItem> ParseStories(string answer)
    {
        var start = answer.IndexOf('[');
        var end = answer.LastIndexOf(']');
        if (start < 0 || end <= start) return [];
        try
        {
            using var doc = JsonDocument.Parse(answer[start..(end + 1)]);
            var list = new List<CollectedItem>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                string? S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var title = S("title");
                var url = S("url");
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url)) continue;
                list.Add(new CollectedItem(title.Trim(), S("summary")?.Trim(), url.Trim(), FeedParser.ParseDate(S("published"))));
            }
            return list;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Grounding links point at a Google redirect; the real article link is in its Location header.</summary>
    public static async Task<Dictionary<string, string>> ResolveAsync(IHttpClientFactory http, IReadOnlyList<string> uris, CancellationToken ct)
    {
        var client = http.CreateClient(RadarOptions.NoRedirectClient);
        var resolved = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(uris.Where(u => u.Length > 0).Distinct(StringComparer.Ordinal), new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct },
            async (uri, token) =>
            {
                if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return;
                if (!parsed.Host.EndsWith("vertexaisearch.cloud.google.com", StringComparison.OrdinalIgnoreCase))
                {
                    resolved[uri] = uri;
                    return;
                }
                try
                {
                    using var res = await client.GetAsync(parsed, HttpCompletionOption.ResponseHeadersRead, token);
                    if (res.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently
                            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.SeeOther
                        && res.Headers.Location is { } location)
                        resolved[uri] = (location.IsAbsoluteUri ? location : new Uri(parsed, location)).ToString();
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !token.IsCancellationRequested)
                {
                    // an unresolvable source is simply not used
                }
            });
        return new Dictionary<string, string>(resolved, StringComparer.Ordinal);
    }

    private static string GeminiError(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m)) return m.GetString() ?? "";
        }
        catch (JsonException) { }
        return raw.Length > 200 ? raw[..200] : raw;
    }
}
