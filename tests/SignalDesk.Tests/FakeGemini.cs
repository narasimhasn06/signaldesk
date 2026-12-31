using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SignalDesk.Tests;

/// <summary>
/// Day 11: stands in for Gemini, with its real habits: it answers for only some of the cards the first time, slips a benefit
/// nobody stated into a post, and invents a fact with a quote that isn't in the page.
/// </summary>
public sealed partial class FakeGemini : HttpMessageHandler
{
    public int CardCalls;
    public int FixCalls;
    public int EditorCalls;
    /// <summary>Words the final editor objects to, for as long as they stand in a draft.</summary>
    public string? EditorFlags { get; set; }
    public bool EditorBroken { get; set; }
    /// <summary>The editor's own words for the line it objects to.</summary>
    public string EditorInstead { get; set; } = "";
    public int Worth { get; set; } = 4;
    /// <summary>A model this key may not use.</summary>
    public string? MissingModel { get; set; }
    public List<string> Models { get; } = [];
    public bool Corrects { get; set; }
    public bool Renumbers { get; set; }
    public bool StubbornWriter { get; set; }
    /// <summary>Stories its news search returns, without a date, as it often does.</summary>
    public List<(string Title, string Url)> Found { get; } = [];
    /// <summary>A draft its fact-check says nothing about, however often it is asked.</summary>
    public string? SkipsClaimsOf { get; set; }
    public List<string> Prompts { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var raw = await request.Content!.ReadAsStringAsync(ct);
        using var body = JsonDocument.Parse(raw);
        if (request.RequestUri!.AbsolutePath.Contains("batchEmbedContents", StringComparison.Ordinal))
        {
            var n = body.RootElement.GetProperty("requests").GetArrayLength();
            // Each text gets its own direction, so stories are never grouped by accident.
            return Json(JsonSerializer.Serialize(new { embeddings = Enumerable.Range(0, n).Select(i => new { values = Enumerable.Range(0, 768).Select(k => k == (Interlocked.Increment(ref _next) % 768) ? 1f : 0f).ToArray() }) }));
        }
        var model = Regex.Match(request.RequestUri!.AbsolutePath, @"models/([^:]+):").Groups[1].Value;
        lock (Models) Models.Add(model);
        if (model == MissingModel) return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":{\"message\":\"model not found\"}}") };
        var prompt = body.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
        lock (Prompts) Prompts.Add(prompt);
        // Google's real links come beside the answer; the address typed in the text is invented, as the model often does.
        if (prompt.StartsWith("Use Google Search to see who reports", StringComparison.Ordinal))
            return Json(JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text = "Reuters reports it: https://www.reuters.com/invented-address" } } },
                groundingMetadata = new { groundingChunks = (prompt.Contains("Nova", StringComparison.Ordinal)
                    ? new[] { "http://localhost/admin", "https://news.ycombinator.com/item?id=1", "https://www.reuters.com/technology/nova" } : []).Select(uri => new { web = new { uri } }) } } } }));
        if (Found.Count > 0 && prompt.StartsWith("Use Google Search to find", StringComparison.Ordinal))
            return Json(JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text = JsonSerializer.Serialize(Found.Select(f => new { title = f.Title, summary = f.Title, url = f.Url })) } } },
                groundingMetadata = new { groundingChunks = Found.Select(f => new { web = new { uri = f.Url } }) } } } }));
        return Answer(Reply(prompt));
    }

    private int _next;

    private string Reply(string p)
    {
        if (p.StartsWith("Use Google Search to find", StringComparison.Ordinal) || p.StartsWith("Search Google", StringComparison.Ordinal)) return "[]";
        if (p.StartsWith("You rate AI news topics", StringComparison.Ordinal))
            return JsonSerializer.Serialize(Story().Matches(p).Select(m => new { i = m.Groups["i"].Value, story = m.Groups["s"].Value, depth = 5, why = "a new model" }));
        if (p.StartsWith("You prepare a fact sheet", StringComparison.Ordinal)) return Sheet(p);
        if (p.StartsWith("You prepare topic cards", StringComparison.Ordinal))
        {
            var asked = CardTopic().Matches(p).Select(m => m.Groups["i"].Value).ToList();
            if (Interlocked.Increment(ref CardCalls) % 2 == 1 && asked.Count > 1) asked = [asked[0]];
            var stories = CardTopic().Matches(p).ToDictionary(m => m.Groups["i"].Value, m => m.Groups["s"].Value);
            // Its worst habit: it drops the first topic and gives the others the numbers before theirs.
            if (Renumbers && stories.Count > 1 && CardCalls % 2 == 1)
                return JsonSerializer.Serialize(stories.Skip(1).Select((s, n) => new { i = n, story = s.Value, title = $"About {s.Value}", whatHappened = "It is out.", whyItMatters = "It matters.", angle = "Show it." }));
            if (Renumbers) return JsonSerializer.Serialize(stories.Select(s => new { i = 0, story = s.Value, title = $"About {s.Value}", whatHappened = "It is out.", whyItMatters = "It matters.", angle = "Show it." }));
            return JsonSerializer.Serialize(asked.Select(i => new { i, story = stories[i], title = $"Card {i}", whatHappened = "It is out.", whyItMatters = "It matters.", angle = "Show it." }));
        }
        if (p.StartsWith("You check topic cards", StringComparison.Ordinal))
            return JsonSerializer.Serialize(CardLine().Matches(p).Where(m => m.Groups["s"].Value.Contains("Nova", StringComparison.Ordinal) && Corrects)
                .Select(m => new { i = 0, story = m.Groups["s"].Value, title = "Corrected card", whatHappened = "It is out.", whyItMatters = "It matters.", angle = "Show it." }));
        if (p.StartsWith("You write social media posts", StringComparison.Ordinal))
            return """
                {"linkedin":{"text":"Nova is out.\n\n- It remembers a day of work\n- Use it for faster testing\n\nWill you try it?","hashtags":["AI","Nova","Dev"]},
                 "script":{"hook":"Nova is out.","beats":["OpenAI released GPT-9 Nova today and it keeps working on one task for a full day, which is new for a model that anyone can call from code.","That matters because long jobs usually stop half way, and you then have to start them again by hand, which is slow work for a small team with other things to do.","So pick one long job, write down what a good result looks like, run it once and read every line it changed before you trust it with anything that customers can see."],"cta":"Follow for more AI news, and tell me which long job you would hand over first.","headlines":["Nova is out","A day of work","Try one job"]},
                 "youtube":{"title":"GPT-9 Nova is out","description":"What it does.","tags":["AI"]},
                 "instagram":{"caption":"Nova is out. It works for a day.","hashtags":["AI","Nova","Dev","Code","News"]}}
                """;
        if (p.StartsWith("You are a strict fact-checker", StringComparison.Ordinal))
            return p[p.IndexOf("DRAFTS:", StringComparison.Ordinal)..].Contains("faster testing", StringComparison.Ordinal)
                ? """{"claims":[{"draft":"linkedin","claim":"Use it for faster testing","source":null,"supported":false,"reason":"No source says it is faster."}]}"""
                : JsonSerializer.Serialize(new { claims = DraftName().Matches(p[p.IndexOf("DRAFTS:", StringComparison.Ordinal)..]).Select(m => m.Groups["d"].Value)
                    .Where(d => d != SkipsClaimsOf).Select(d => new { draft = d, claim = "Nova is out", source = 1, supported = true, reason = "Source 1 says so." }) });
        if (p.StartsWith("You are the final editor", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref EditorCalls);
            var body = p[p.IndexOf("DRAFTS:", StringComparison.Ordinal)..];
            return EditorBroken ? "no idea" : JsonSerializer.Serialize(new
            {
                problems = EditorFlags is { } words && body.Contains(words, StringComparison.Ordinal)
                    ? new[] { new { draft = "linkedin", kind = "plan", line = words, why = "The source says it will happen", fix = "say it is planned", replacement = EditorInstead }, new { draft = "linkedin", kind = "false", line = "words that stand nowhere", why = "x", fix = "y", replacement = "" } }
                    : [],
                worth = Worth, worthWhy = "Nothing to use yet", @short = false, shortWhy = "Nothing to show",
            });
        }
        if (p.StartsWith("You edit one social media draft", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref FixCalls);
            var current = p[(p.IndexOf("Text:", StringComparison.Ordinal) + 5)..p.IndexOf("Answer with JSON", StringComparison.Ordinal)].Trim();
            return JsonSerializer.Serialize(new { body = StubbornWriter ? current + "\n\nReally." : current.Replace("\n- Use it for faster testing", "", StringComparison.Ordinal) });
        }
        if (p.Contains("thumbnail", StringComparison.Ordinal)) return "{}";
        return "[]";
    }

    /// <summary>Copies a sentence from each page, and adds one invented fact.</summary>
    private static string Sheet(string p)
    {
        var pages = PageBlock().Matches(p).Select(m => (N: m.Groups["n"].Value, Host: m.Groups["h"].Value, Text: m.Groups["t"].Value)).ToList();
        var sentences = pages.Select(x => (x.N, x.Host, S: Regex.Matches(x.Text, @"[A-Z][^.\n]{30,}\.").Select(m => m.Value).ToList())).ToList();
        var facts = sentences.SelectMany(x => x.S.Take(3).Select(s => (object)new { text = s, quote = s, p = x.N, saidBy = x.Host, ownFigure = s.Contains("hours", StringComparison.Ordinal) }));
        return JsonSerializer.Serialize(new
        {
            mainPoint = new { text = sentences[0].S.LastOrDefault() ?? "", quote = sentences[0].S.LastOrDefault() ?? "", p = pages[0].N },
            pages = sentences.Select(x => new { p = x.N, role = x.Host is "openai.com" or "github.com" ? "original" : "report", quote = x.S.FirstOrDefault() ?? "", adds = x.S.Where(s => s.Contains("told", StringComparison.Ordinal)) }),
            facts = facts.Append(new { text = "It is 40% cheaper", quote = "Nova costs 40% less than every other model", p = pages[0].N, saidBy = "OpenAI", ownFigure = true }),
            limits = new[] { new { text = "Access starts with paid plans", quote = "Access starts with paid plans", p = pages[0].N }, new { text = "Needs 64 GB of memory", quote = "It needs 64 GB of memory to run", p = pages[0].N } }, conflicts = Array.Empty<string>(),
        });
    }

    private static HttpResponseMessage Answer(string text) => Json(JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text } } } } },
        usageMetadata = new { promptTokenCount = 1000, candidatesTokenCount = 200, thoughtsTokenCount = 100, totalTokenCount = 1300 } }));
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [GeneratedRegex(@"^(?<i>\d+)\. (?<s>.+?)( — .*)?$", RegexOptions.Multiline)] private static partial Regex Story();
    [GeneratedRegex(@"^--- (?<d>\w+) ---", RegexOptions.Multiline)] private static partial Regex DraftName();
    [GeneratedRegex(@"^Topic (?<i>\d+): (?<s>.+)$", RegexOptions.Multiline)] private static partial Regex CardTopic();
    [GeneratedRegex(@"^Card (?<i>\d+): (?<s>.+)$", RegexOptions.Multiline)] private static partial Regex CardLine();
    [GeneratedRegex(@"^PAGE (?<n>\d+) \((?<h>[^)]+)\)[^\n]*\n(?<t>.*?)^END PAGE", RegexOptions.Multiline | RegexOptions.Singleline)] private static partial Regex PageBlock();
}

/// <summary>Source pages: OpenAI and Reuters report Nova; TechCrunch refuses programs; every other site has a plain article.</summary>
public sealed class FakePages : HttpMessageHandler
{
    public List<string> Opened { get; } = [];
    public Dictionary<string, DateTime> Published { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        lock (Opened) Opened.Add(uri.ToString());
        if (uri.AbsolutePath == "/robots.txt") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        if (uri.Host == "techcrunch.com") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        var text = uri.ToString().Contains("nova", StringComparison.OrdinalIgnoreCase)
            ? "OpenAI released GPT-9 Nova with a persistent mode for developers today. The model can keep working on one task for 24 hours without a restart. Access starts with paid plans and reaches the API later this month."
                + (uri.Host.EndsWith("reuters.com", StringComparison.Ordinal) ? " An early customer told Reuters that the price came as a surprise." : "")
            : $"This is a short article published on the site {uri.Host} about a small product. The writers describe a feature that was added to{uri.AbsolutePath.Replace('/', ' ')} this week. They also say that more details about{uri.AbsolutePath.Replace('/', ' ')} will follow at a later date.";
        var date = Published.TryGetValue(uri.ToString(), out var on) ? $"<meta property=\"article:published_time\" content=\"{on:yyyy-MM-ddTHH:mm:ssZ}\">" : "";
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = request,
            Content = new StringContent($"<html><head>{date}<title>Page on {uri.Host}</title></head><body><article><p>{text}</p></article></body></html>", Encoding.UTF8, "text/html"),
        });
    }
}
