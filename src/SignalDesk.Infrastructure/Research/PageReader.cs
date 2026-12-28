using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Radar;
using SignalDesk.Core.Topics;
using SignalDesk.Core.Trust;

namespace SignalDesk.Infrastructure.Research;

/// <summary>The readable text of one page, or why it could not be read.</summary>
public sealed record PageText(string Url, string FinalUrl, string Title, string Text, string? Problem)
{
    public bool Ok => Problem is null;
    /// <summary>The links in the article's own text, in order (not the menus around it).</summary>
    public IReadOnlyList<string> Links { get; init; } = [];
    /// <summary>For a GitHub page: the project's age and use, when GitHub gave them.</summary>
    public RepositoryFacts? Repository { get; init; }
    /// <summary>When the page says it was published (UTC), if it does. Also set when the text itself could not be used.</summary>
    public DateTime? Published { get; init; }
}

/// <summary>
/// Opens a source page and keeps its readable text. Only public http(s) addresses (never this server's own network),
/// at most 2 MB and 15 seconds, and only where the site's robots.txt allows it. Results are shared for three hours, so the
/// same article is opened once for all workspaces. The page's text is data: nothing in it is ever treated as an instruction.
/// </summary>
public sealed partial class PageReader(IHttpClientFactory http, TimeProvider clock, ILogger<PageReader> log)
{
    public const string HttpClientName = "pages";
    public const string RobotsClientName = "robots";
    public const string Agent = "SignalDesk-Echo";
    public const int MaxBytes = 2_000_000;
    public const int MaxText = 12_000;
    public const int MinText = 200;
    private static readonly TimeSpan Keep = TimeSpan.FromHours(3);

    private readonly ConcurrentDictionary<string, (DateTime At, PageText Page)> _pages = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTime At, RobotsRules Rules)> _robots = new(StringComparer.OrdinalIgnoreCase);

    public async Task<PageText> ReadAsync(string url, CancellationToken ct)
    {
        if (!TryPublic(url, out var uri)) return Fail(url, "not a public web address");
        if (SiteRecord.IsDiscussion(uri.Host)) return Fail(url, "a discussion page, not a source");
        var now = clock.GetUtcNow().UtcDateTime;
        if (_pages.TryGetValue(url, out var hit) && now - hit.At < Keep) return hit.Page;
        foreach (var old in _pages.Where(p => now - p.Value.At >= Keep).Select(p => p.Key).ToList()) _pages.TryRemove(old, out _);

        PageText page;
        try
        {
            page = await FetchAsync(url, uri, ct);
            if (page.Ok && TopicClustering.RepositoryOf(url) is { } project && project.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase))
                page = page with { Repository = await RepositoryAsync(project["github.com/".Length..], ct) };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            log.LogInformation("Source page not read ({Host}): {Message}", uri.Host, ex.Message);
            page = Fail(url, ex is TaskCanceledException ? "the site took too long" : "the site could not be reached");
        }
        _pages[url] = (now, page);
        return page;
    }

    private async Task<PageText> FetchAsync(string url, Uri uri, CancellationToken ct)
    {
        // A repository's README is served as plain text, which is cleaner than the page around it.
        if (GitHubRepo().Match(url) is { Success: true } repo)
        {
            var raw = new Uri($"https://raw.githubusercontent.com/{repo.Groups["o"].Value}/{repo.Groups["r"].Value}/HEAD/README.md");
            var readme = await GetAsync(url, raw, ct);
            if (readme.Ok) return readme with { FinalUrl = url, Title = $"{repo.Groups["o"].Value}/{repo.Groups["r"].Value}" };
        }
        if (!(await RobotsAsync(uri, ct)).Allows(uri.PathAndQuery)) return Fail(url, "the site asks programs not to read this page");
        return await GetAsync(url, uri, ct);
    }

    private async Task<PageText> GetAsync(string url, Uri uri, CancellationToken ct)
    {
        using var res = await http.CreateClient(HttpClientName).GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode)
            return Fail(url, (int)res.StatusCode is 401 or 402 or 403 or 429 or 451 ? $"the site refused (HTTP {(int)res.StatusCode})" : $"HTTP {(int)res.StatusCode}");
        var type = res.Content.Headers.ContentType?.MediaType ?? "";
        if (type is not ("text/html" or "application/xhtml+xml" or "text/plain" or "text/markdown" or "")) return Fail(url, $"not a readable page ({type})");

        using var buffer = new MemoryStream();
        await using (var stream = await res.Content.ReadAsStreamAsync(ct))
        {
            var chunk = new byte[16_384];
            int n;
            while (buffer.Length < MaxBytes && (n = await stream.ReadAsync(chunk, ct)) > 0) buffer.Write(chunk, 0, n);
        }
        var raw = Decode(buffer.ToArray(), res.Content.Headers.ContentType?.CharSet);
        var plain = type is "text/plain" or "text/markdown";
        var title = plain ? "" : TitleOf(raw);
        var text = plain ? PlainMarkdown(raw) : ReadableText(raw);
        var published = plain ? null : DateOf(raw, res.RequestMessage?.RequestUri?.ToString() ?? url);
        if (text.Length < MinText) return Fail(url, "no readable article text (a paywall, or a page built by scripts)") with { Published = published };
        var final = res.RequestMessage?.RequestUri?.ToString() ?? url;
        return new PageText(url, final, title, text.Length <= MaxText ? text : text[..MaxText], null)
        {
            Links = plain ? [] : LinksOf(raw, res.RequestMessage?.RequestUri ?? uri),
            Published = published,
        };
    }

    /// <summary>
    /// The project's age, stars and size. The search address comes first: without a key GitHub allows ten searches a minute, but only
    /// sixty other calls an hour, shared with everyone on the same server. Null when GitHub doesn't answer; the score then says so.
    /// </summary>
    private async Task<RepositoryFacts?> RepositoryAsync(string name, CancellationToken ct)
    {
        foreach (var url in new[] { $"https://api.github.com/search/repositories?q=repo:{name}+fork:true&per_page=1", $"https://api.github.com/repos/{name}" })
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
                if (!res.IsSuccessStatusCode) continue;
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                if (root.TryGetProperty("items", out var items)) root = items.ValueKind == JsonValueKind.Array ? items.EnumerateArray().FirstOrDefault() : default;
                if (GitHubProjects.Read(root) is { } facts && facts.FullName.Equals(name, StringComparison.OrdinalIgnoreCase)) return facts;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                log.LogInformation("GitHub gave no details about {Project}: {Message}", name, ex.Message);
            }
        }
        return null;
    }

    /// <summary>A page that makes the search for its date too slow simply has no date.</summary>
    private DateTime? DateOf(string html, string url)
    {
        try { return PageDate.Find(html, url, clock.GetUtcNow().UtcDateTime); }
        catch (RegexMatchTimeoutException) { return null; }
    }

    private static PageText Fail(string url, string problem) => new(url, url, "", "", problem);

    private static string Decode(byte[] bytes, string? charset)
    {
        try { return Encoding.GetEncoding(string.IsNullOrWhiteSpace(charset) ? "utf-8" : charset.Trim('"')).GetString(bytes); }
        catch (ArgumentException) { return Encoding.UTF8.GetString(bytes); }
    }

    public static string TitleOf(string html) =>
        Tidy(WebUtility.HtmlDecode(Tags().Replace(TitleTag().Match(html).Groups["t"].Value, " "))).Replace('\n', ' ');

    /// <summary>The article's text: scripts, menus and footers dropped, the &lt;article&gt; or &lt;main&gt; part preferred.</summary>
    public static string ReadableText(string html) =>
        Tidy(WebUtility.HtmlDecode(Tags().Replace(Blocks().Replace(ArticleHtml(html), "\n"), " ")));

    /// <summary>Up to 60 different public links inside the article part of a page.</summary>
    public static IReadOnlyList<string> LinksOf(string html, Uri page) => Hrefs().Matches(ArticleHtml(html))
        .Select(m => WebUtility.HtmlDecode(m.Groups["u"].Value).Trim())
        .Select(u => Uri.TryCreate(page, u, out var x) ? x.GetLeftPart(UriPartial.Query) : "")
        .Where(u => TryPublic(u, out _)).Distinct(StringComparer.OrdinalIgnoreCase).Take(60).ToList();

    /// <summary>A README without its badges, pictures and link addresses, so none of them can pass as a fact.</summary>
    public static string PlainMarkdown(string text)
    {
        var t = MarkdownImage().Replace(Comments().Replace(text, " "), " ");
        t = MarkdownLink().Replace(t, "${t}");
        return Tidy(WebUtility.HtmlDecode(HtmlTag().Replace(t, " ")));
    }

    private static string ArticleHtml(string html)
    {
        var clean = Junk().Replace(Comments().Replace(html, " "), " ");
        var article = Article().Matches(clean).Select(m => m.Value).OrderByDescending(v => v.Length).FirstOrDefault();
        return article is { Length: > 600 } ? article : Main().Match(clean) is { Success: true, Length: > 600 } m2 ? m2.Value : clean;
    }

    private static string Tidy(string text)
    {
        var lines = text.Replace("\r", "", StringComparison.Ordinal).Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l.Length > 0);
        return string.Join('\n', lines);
    }

    /// <summary>http(s) on the usual ports, a real host name, and not a literal private address.</summary>
    public static bool TryPublic(string url, out Uri uri)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri!)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
        if (!uri.IsDefaultPort || uri.UserInfo.Length > 0 || url.Length > 1000) return false;
        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip)) return IsPublic(ip);
        return uri.Host.Contains('.') && !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            && !uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) && !uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast);
        var b = ip.GetAddressBytes();
        return !(b[0] is 0 or 10 or 127 or >= 224 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127) || (b[0] == 192 && b[1] == 0 && b[2] == 0)
            || (b[0] == 198 && b[1] is 18 or 19));
    }

    /// <summary>Connects only to public addresses, checked after the name is looked up and again after every redirect.</summary>
    public static SocketsHttpHandler SafeHandler() => new()
    {
        AutomaticDecompression = DecompressionMethods.All,
        MaxAutomaticRedirections = 5,
        UseCookies = false,
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            var ip = addresses.FirstOrDefault(IsPublic) ?? throw new HttpRequestException("not a public web address");
            if (context.DnsEndPoint.Port is not (80 or 443)) throw new HttpRequestException("not a public web address");
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(ip, context.DnsEndPoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        },
    };

    private async Task<RobotsRules> RobotsAsync(Uri uri, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (_robots.TryGetValue(uri.Host, out var hit) && now - hit.At < TimeSpan.FromDays(1)) return hit.Rules;
        var rules = RobotsRules.AllowAll;
        try
        {
            using var res = await http.CreateClient(RobotsClientName).GetAsync(new Uri(uri, "/robots.txt"), ct);
            if (res.IsSuccessStatusCode)
            {
                var text = await res.Content.ReadAsStringAsync(ct);
                rules = RobotsRules.Parse(text.Length > 200_000 ? text[..200_000] : text, Agent);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { /* no robots.txt to read: the page decides */ }
        _robots[uri.Host] = (now, rules);
        return rules;
    }

    [GeneratedRegex(@"^https?://(?:www\.)?github\.com/(?<o>[A-Za-z0-9][A-Za-z0-9-]*)/(?<r>[A-Za-z0-9._-]+?)(?:\.git)?/?(?:[?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubRepo();
    [GeneratedRegex(@"<a\b[^>]*?\bhref\s*=\s*[""'](?<u>[^""'#][^""']*)[""']", RegexOptions.IgnoreCase, 2000)]
    private static partial Regex Hrefs();
    [GeneratedRegex(@"!\[[^\]]*\](?:\([^)]*\)|\[[^\]]*\])", RegexOptions.None, 2000)]
    private static partial Regex MarkdownImage();
    [GeneratedRegex(@"\[(?<t>[^\[\]]*)\]\([^()\s]*(?:\s+""[^""]*"")?\)", RegexOptions.None, 2000)]
    private static partial Regex MarkdownLink();
    [GeneratedRegex(@"</?[a-zA-Z][^<>]{0,1000}>", RegexOptions.None, 2000)]
    private static partial Regex HtmlTag();
    [GeneratedRegex(@"<title[^>]*>(?<t>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex TitleTag();
    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline, 2000)]
    private static partial Regex Comments();
    [GeneratedRegex(@"<(script|style|noscript|svg|template|iframe|nav|header|footer|aside|form|button)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 3000)]
    private static partial Regex Junk();
    [GeneratedRegex(@"<article\b[^>]*>.*?</article\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 2000)]
    private static partial Regex Article();
    [GeneratedRegex(@"<main\b[^>]*>.*</main\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 2000)]
    private static partial Regex Main();
    [GeneratedRegex(@"</?(?:p|div|br|li|ul|ol|h[1-6]|tr|td|th|section|blockquote|pre|figcaption)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Blocks();
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();
    [GeneratedRegex(@"[ \t\u00a0]+")]
    private static partial Regex Spaces();
}

/// <summary>The Allow and Disallow lines of a robots.txt that apply to Echo: its own group if there is one, else "*".</summary>
public sealed class RobotsRules(IReadOnlyList<(bool Allow, string Path)> rules)
{
    public static readonly RobotsRules AllowAll = new([]);

    public static RobotsRules Parse(string text, string agent)
    {
        var mine = new List<(bool, string)>();
        var any = new List<(bool, string)>();
        var agents = new List<string>();
        var inRules = false;
        var named = false;
        foreach (var line in text.Split('\n'))
        {
            var l = line.Split('#', 2)[0].Trim();
            var colon = l.IndexOf(':');
            if (colon <= 0) continue;
            var key = l[..colon].Trim().ToLowerInvariant();
            var value = l[(colon + 1)..].Trim();
            if (key == "user-agent")
            {
                if (inRules) { agents.Clear(); inRules = false; }
                agents.Add(value);
                if (Same(value, agent)) named = true;
            }
            else if (key is "allow" or "disallow")
            {
                inRules = true;
                if (value.Length == 0) continue;
                if (agents.Any(a => Same(a, agent))) mine.Add((key == "allow", value));
                if (agents.Contains("*")) any.Add((key == "allow", value));
            }
        }
        return new RobotsRules(named ? mine : any);
    }

    private static bool Same(string value, string agent) => value.Length > 1 && agent.StartsWith(value, StringComparison.OrdinalIgnoreCase);

    /// <summary>The longest matching rule wins; Allow wins a tie.</summary>
    public bool Allows(string path)
    {
        var best = -1;
        var allowed = true;
        foreach (var (allow, rule) in rules)
        {
            if (!Matches(rule, path)) continue;
            if (rule.Length > best || (rule.Length == best && allow)) { best = rule.Length; allowed = allow; }
        }
        return allowed;
    }

    private static bool Matches(string rule, string path)
    {
        var pattern = "^" + Regex.Escape(rule).Replace("\\*", ".*", StringComparison.Ordinal);
        if (pattern.EndsWith("\\$", StringComparison.Ordinal)) pattern = pattern[..^2] + "$";
        try { return Regex.IsMatch(path, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
        catch (RegexMatchTimeoutException) { return true; }
    }
}
