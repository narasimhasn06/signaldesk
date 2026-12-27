using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace SignalDesk.Tests;

/// <summary>
/// Stands in for the internet during tests: every feed URL gets a small RSS feed dated around "now",
/// Hacker News and GitHub get JSON, and The Verge's feed is broken (HTTP 500) so a failing source can be checked.
/// </summary>
public sealed class FakeNewsWeb : HttpMessageHandler
{
    public const string BrokenHost = "theverge.com";
    public const string SharedStory = "OpenAI releases GPT-9 Nova with a 24-hour persistent mode";
    public const string SharedStoryUrl = "https://openai.com/index/gpt-9-nova/";
    public const string BannedWord = "crypto";
    private int _requests;
    public int Requests => _requests;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref _requests);
        var uri = request.RequestUri!;
        var host = uri.Host.StartsWith("www.", StringComparison.Ordinal) ? uri.Host[4..] : uri.Host;
        var now = DateTimeOffset.UtcNow;

        if (host == BrokenHost) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        if (host == "hacker-news.firebaseio.com")
        {
            if (uri.AbsolutePath.EndsWith("topstories.json", StringComparison.Ordinal)) return Json("[101, 102, 103]");
            var id = uri.Segments[^1].Replace(".json", "", StringComparison.Ordinal);
            var time = now.AddHours(-3).ToUnixTimeSeconds();
            return id switch
            {
                "101" => Json($$"""{"id":101,"type":"story","title":"Show HN: A tiny LLM router written in Go","url":"https://github.com/example/llm-router","score":120,"descendants":40,"time":{{time}}}"""),
                "102" => Json($$"""{"id":102,"type":"story","title":"Why I moved my blog to a static site","url":"https://blog.example.com/static","score":80,"time":{{time}}}"""),
                // The same OpenAI story as the feed, with a tracking parameter: must merge, not duplicate.
                "103" => Json($$"""{"id":103,"type":"story","title":"GPT-9 Nova is out","url":"https://openai.com/index/gpt-9-nova?utm_source=hackernews","score":300,"time":{{time}}}"""),
                _ => Json("null"),
            };
        }

        if (host == "api.github.com")
        {
            var created = now.AddHours(-20).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var topic = uri.Query.Contains("ai-agents", StringComparison.Ordinal) ? "agent" : "llm";
            return Json($$"""
                {"total_count":2,"items":[{"full_name":"example/{{topic}}-kit","html_url":"https://github.com/example/{{topic}}-kit",
                  "description":"A {{topic}} starter kit","stargazers_count":512,"language":"Python","created_at":"{{created}}","size":900},
                 {"full_name":"copycat/anthropics-{{topic}}s","html_url":"https://github.com/copycat/anthropics-{{topic}}s",
                  "description":"What are Agent Skills?","stargazers_count":11,"language":"Python","created_at":"{{created}}","size":14}]}
                """);
        }

        return Rss(host, now);
    }

    private static Task<HttpResponseMessage> Json(string body) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static Task<HttpResponseMessage> Rss(string host, DateTimeOffset now)
    {
        string Date(double hoursAgo) => now.AddHours(-hoursAgo).ToString("r", CultureInfo.InvariantCulture);
        var sb = new StringBuilder("""<?xml version="1.0" encoding="UTF-8"?><rss version="2.0"><channel><title>Fake</title>""");
        void Add(string title, string link, double hoursAgo, string description = "A short summary.") =>
            sb.Append($"<item><title>{WebUtility.HtmlEncode(title)}</title><link>{WebUtility.HtmlEncode(link)}</link>" +
                      $"<description>{WebUtility.HtmlEncode(description)}</description><pubDate>{Date(hoursAgo)}</pubDate></item>");

        // Two unique AI stories per site (made-up words, so different sites never look alike).
        Add($"AI {Words(host, 0)}", $"https://{host}/story/{Words(host, 0).Replace(' ', '-')}?utm_source=rss", 4);
        Add($"AI {Words(host, 1)}", $"https://{host}/story/{Words(host, 1).Replace(' ', '-')}", 30);
        // Dropped: too old, and sponsored.
        Add($"AI {Words(host, 2)} from last week", $"https://{host}/story/old-{Words(host, 2).Replace(' ', '-')}", 24 * 6);
        Add("Sponsored: the best AI laptops this season", $"https://{host}/deals/laptops", 2);
        // Dropped only where "crypto" is a banned topic.
        Add($"AI {BannedWord} token surges {Words(host, 3)}", $"https://{host}/story/token-{Words(host, 3).Replace(' ', '-')}", 6);
        // The same story on two sites with different links: merged by title.
        if (host == "openai.com") Add(SharedStory, SharedStoryUrl, 8);
        if (host == "techcrunch.com") Add("OpenAI Releases GPT-9 Nova, With a 24-Hour 'Persistent Mode'", "https://techcrunch.com/2026/12/gpt-9-nova", 7);

        sb.Append("</channel></rss>");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sb.ToString(), Encoding.UTF8, "application/rss+xml") });
    }

    /// <summary>Three made-up words from the host and an index, e.g. "kavo rine tusa".</summary>
    private static string Words(string host, int index)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{host}#{index}"));
        const string consonants = "bdfgklmnprstvz";
        const string vowels = "aeiou";
        var words = new string[3];
        for (var w = 0; w < 3; w++)
        {
            var chars = new char[4];
            for (var c = 0; c < 4; c++)
            {
                var b = hash[w * 4 + c];
                chars[c] = c % 2 == 0 ? consonants[b % consonants.Length] : vowels[b % vowels.Length];
            }
            words[w] = new string(chars);
        }
        return string.Join(' ', words);
    }
}
