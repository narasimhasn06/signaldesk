using SignalDesk.Core.Domain;
using SignalDesk.Core.Radar;
using SignalDesk.Infrastructure.Radar;

namespace SignalDesk.Tests;

/// <summary>Day 3: the pure rules of the news radar.</summary>
public class RadarRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 1, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Window = TimeSpan.FromHours(72);

    // --- URL canonicalisation ---

    [Theory]
    [InlineData("https://www.OpenAI.com/index/gpt-9/?utm_source=x&utm_medium=rss#top", "https://openai.com/index/gpt-9")]
    [InlineData("http://openai.com/index/gpt-9", "https://openai.com/index/gpt-9")]
    [InlineData("https://openai.com:443/index/gpt-9/", "https://openai.com/index/gpt-9")]
    [InlineData("https://news.ycombinator.com/item?id=42", "https://news.ycombinator.com/item?id=42")]
    [InlineData("https://example.com/a?b=2&a=1&fbclid=zzz&ref=hn", "https://example.com/a?a=1&b=2")]
    [InlineData("https://example.com", "https://example.com/")]
    [InlineData("https://example.com:8443/x", "https://example.com:8443/x")]
    public void Canonical_url_drops_tracking_and_noise(string input, string expected) =>
        Assert.Equal(expected, UrlCanonicalizer.Canonicalize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("/relative/path")]
    [InlineData("ftp://example.com/file")]
    [InlineData("javascript:alert(1)")]
    public void Non_web_links_have_no_canonical_form(string? input) => Assert.Null(UrlCanonicalizer.Canonicalize(input));

    [Fact]
    public void Path_case_is_kept_because_paths_can_be_case_sensitive() =>
        Assert.Equal("https://github.com/Org/Repo", UrlCanonicalizer.Canonicalize("https://GitHub.com/Org/Repo/"));

    // --- Title similarity ---

    [Fact]
    public void Same_story_with_different_punctuation_and_case_matches()
    {
        var a = TitleSimilarity.Normalize("OpenAI releases GPT-9 Nova with a 24-hour persistent mode");
        var b = TitleSimilarity.Normalize("OpenAI Releases GPT-9 Nova, With a 24-Hour 'Persistent Mode'");
        Assert.True(TitleSimilarity.AreNearDuplicates(a, b, 0.6));
    }

    [Fact]
    public void Different_stories_about_the_same_company_do_not_match()
    {
        var a = TitleSimilarity.Normalize("OpenAI releases GPT-9 Nova with a 24-hour persistent mode");
        var b = TitleSimilarity.Normalize("OpenAI signs data centre deal in Norway");
        Assert.False(TitleSimilarity.AreNearDuplicates(a, b, 0.6));
    }

    [Fact]
    public void Very_short_titles_match_only_when_identical()
    {
        Assert.False(TitleSimilarity.AreNearDuplicates(TitleSimilarity.Normalize("OpenAI news"), TitleSimilarity.Normalize("OpenAI news today"), 0.6));
        Assert.True(TitleSimilarity.AreNearDuplicates(TitleSimilarity.Normalize("OpenAI news"), TitleSimilarity.Normalize("OPENAI NEWS!"), 0.6));
    }

    // --- Filters ---

    private static CollectedItem Item(string title, double hoursAgo, string url = "https://example.com/story", string? summary = null) =>
        new(title, summary, url, Now.AddHours(-hoursAgo));

    private static DropReason Check(CollectedItem item, string[]? banned = null, bool requireAi = false, bool allowUndated = false) =>
        NewsFilters.Check(item, Now, TimeSpan.FromHours(48), banned ?? [], requireAi, allowUndated, out _);

    [Theory]
    [InlineData(1, DropReason.None)]
    [InlineData(47.9, DropReason.None)]
    [InlineData(48.1, DropReason.TooOld)]
    [InlineData(24 * 5, DropReason.TooOld)]
    public void Items_older_than_48_hours_are_dropped(double hoursAgo, DropReason expected) =>
        Assert.Equal(expected, Check(Item("AI agents get memory", hoursAgo)));

    [Fact]
    public void Future_dates_count_as_now()
    {
        var reason = NewsFilters.Check(Item("AI agents get memory", -5), Now, TimeSpan.FromHours(48), [], false, false, out var published);
        Assert.Equal(DropReason.None, reason);
        Assert.Equal(Now, published);
    }

    [Fact]
    public void Undated_feed_items_are_dropped_but_grounded_search_items_are_kept()
    {
        var undated = new CollectedItem("AI agents get memory", null, "https://example.com/a", null);
        Assert.Equal(DropReason.Undated, Check(undated));
        Assert.Equal(DropReason.None, Check(undated, allowUndated: true));
    }

    [Theory]
    [InlineData("Sponsored: the best AI laptop deals", null, "https://example.com/deals")]
    [InlineData("Build agents faster", "This post is brought to you by Acme Cloud.", "https://example.com/agents")]
    [InlineData("Ten AI tools", null, "https://example.com/sponsored/ten-ai-tools")]
    public void Sponsored_items_are_dropped(string title, string? summary, string url) =>
        Assert.Equal(DropReason.Sponsored, Check(Item(title, 2, url, summary)));

    [Fact]
    public void Banned_topics_match_whole_words_in_any_case()
    {
        Assert.Equal(DropReason.BannedTopic, Check(Item("AI Crypto token surges", 2), ["crypto"]));
        Assert.Equal(DropReason.BannedTopic, Check(Item("New model", 2, summary: "Built for sports betting apps"), ["sports betting"]));
        Assert.Equal(DropReason.None, Check(Item("Cryptography research with AI", 2), ["crypto"]));
    }

    [Theory]
    [InlineData("Show HN: An open-source LLM router", true)]
    [InlineData("Claude can now run for hours", true)]
    [InlineData("GPT-6.3 Astra benchmarks", true)]
    [InlineData("Why I moved my blog to a static site", false)]
    [InlineData("Rain in Bengaluru", false)]
    public void Ai_keyword_filter(string title, bool isAi) => Assert.Equal(isAi, NewsFilters.MentionsAi(title));

    [Fact]
    public void Items_without_a_usable_link_are_invalid() =>
        Assert.Equal(DropReason.Invalid, Check(Item("AI news", 1, url: "/relative")));

    // --- Duplicate merge ---

    private static AcceptedItem Accepted(string title, string url, string source, int weight, double hoursAgo = 2) =>
        new(new CollectedItem(title, null, url, Now.AddHours(-hoursAgo)) { SourceName = source, SourceWeight = weight, SourceKind = SourceKind.Rss },
            UrlCanonicalizer.Canonicalize(url)!, TitleSimilarity.Normalize(title), Now.AddHours(-hoursAgo));

    [Fact]
    public void Same_link_from_two_sources_becomes_one_item_with_both_sources()
    {
        var r = NewsDeduper.Merge([], [
            Accepted("OpenAI releases GPT-9 Nova", "https://openai.com/index/gpt-9-nova/", "OpenAI News", 5),
            Accepted("GPT-9 Nova is out", "https://openai.com/index/gpt-9-nova?utm_source=hn", "Hacker News (AI)", 3),
        ], Guid.NewGuid(), Guid.NewGuid(), Now, Window, 0.6);

        var item = Assert.Single(r.Added);
        Assert.Equal(1, r.Merged);
        Assert.Equal(new[] { "OpenAI News", "Hacker News (AI)" }, item.SourceNames);
        Assert.Equal(2, item.SourceCount);
        Assert.Equal("OpenAI releases GPT-9 Nova", item.Title);   // the higher-weight source keeps its title
        Assert.Equal(5, item.MaxSourceWeight);
    }

    [Fact]
    public void Near_same_title_within_72_hours_is_merged_but_not_outside()
    {
        var inside = NewsDeduper.Merge([], [
            Accepted("OpenAI releases GPT-9 Nova with persistent mode", "https://openai.com/a", "OpenAI News", 5, 2),
            Accepted("OpenAI Releases GPT-9 Nova, With Persistent Mode", "https://techcrunch.com/b", "TechCrunch AI", 4, 10),
        ], Guid.NewGuid(), Guid.NewGuid(), Now, Window, 0.6);
        Assert.Single(inside.Added);

        var existing = new NewsItem
        {
            Title = "OpenAI releases GPT-9 Nova with persistent mode", Url = "https://openai.com/a", CanonicalUrl = "https://openai.com/a",
            TitleKey = TitleSimilarity.Normalize("OpenAI releases GPT-9 Nova with persistent mode"),
            PublishedAt = Now.AddHours(-100), SourceNames = ["OpenAI News"],
        };
        var outside = NewsDeduper.Merge([existing], [
            Accepted("OpenAI Releases GPT-9 Nova, With Persistent Mode", "https://techcrunch.com/b", "TechCrunch AI", 4, 2),
        ], Guid.NewGuid(), Guid.NewGuid(), Now, Window, 0.6);
        Assert.Single(outside.Added);
        Assert.Empty(outside.Updated);
    }

    [Fact]
    public void A_story_already_stored_gets_the_new_source_instead_of_a_second_row()
    {
        var existing = new NewsItem
        {
            Title = "Gemini 4 Carbon ships", Url = "https://blog.google/x", CanonicalUrl = "https://blog.google/x",
            TitleKey = TitleSimilarity.Normalize("Gemini 4 Carbon ships"), PublishedAt = Now.AddHours(-5),
            SourceNames = ["Google AI (The Keyword)"], MaxSourceWeight = 4,
        };
        var r = NewsDeduper.Merge([existing], [Accepted("Gemini 4 Carbon ships", "https://blog.google/x/", "Hacker News (AI)", 3)],
            Guid.NewGuid(), Guid.NewGuid(), Now, Window, 0.6);
        Assert.Empty(r.Added);
        Assert.Same(existing, Assert.Single(r.Updated));
        Assert.Equal(2, existing.SourceCount);
    }

    // --- Feed parsing ---

    [Fact]
    public void Rss_items_are_read_with_html_stripped_and_dates_in_utc()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0"><channel><title>T</title>
              <item><title>AI &amp; agents</title><link>https://example.com/1</link>
                <description><![CDATA[<p>Hello <b>world</b></p>]]></description><pubDate>Mon, 21 Dec 2026 09:30:00 +0530</pubDate></item>
              <item><title>Second</title><guid>https://example.com/2</guid><pubDate>Mon, 21 Dec 2026 04:00:00 GMT</pubDate></item>
              <item><title></title><link>https://example.com/no-title</link></item>
            </channel></rss>
            """;
        var items = FeedParser.Parse(xml);
        Assert.Equal(2, items.Count);
        Assert.Equal("AI & agents", items[0].Title);
        Assert.Equal("Hello world", items[0].Summary);
        Assert.Equal(new DateTime(2026, 12, 21, 4, 0, 0, DateTimeKind.Utc), items[0].PublishedAt);
        Assert.Equal("https://example.com/2", items[1].Url);
    }

    [Fact]
    public void Atom_entries_use_the_alternate_link_and_published_date()
    {
        const string xml = """
            <feed xmlns="http://www.w3.org/2005/Atom"><title>S</title>
              <entry><title>Claude tip</title><link rel="self" href="https://x.test/self"/><link rel="alternate" href="https://x.test/post"/>
                <published>2026-12-21T10:00:00+00:00</published><updated>2026-12-21T12:00:00Z</updated><summary>Short</summary></entry>
            </feed>
            """;
        var item = Assert.Single(FeedParser.Parse(xml));
        Assert.Equal("https://x.test/post", item.Url);
        Assert.Equal(new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc), item.PublishedAt);
    }

    [Theory]
    [InlineData("<html><body>Not a feed</body></html>")]
    [InlineData("{\"json\": true}")]
    public void Non_feeds_raise_a_format_error(string text) => Assert.Throws<FormatException>(() => FeedParser.Parse(text));

    [Theory]
    [InlineData("Tue, 22 Dec 2026 06:30:00 PST", 2026, 12, 22, 14, 30)]
    [InlineData("22 Dec 2026 06:30:00 EST", 2026, 12, 22, 11, 30)]
    [InlineData("2026-12-22T06:30:00Z", 2026, 12, 22, 6, 30)]
    public void Feed_dates_in_common_formats(string text, int y, int mo, int d, int h, int mi) =>
        Assert.Equal(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc), FeedParser.ParseDate(text));

    // --- Grounded search ---

    [Fact]
    public void Grounded_answer_keeps_only_stories_backed_by_a_real_source()
    {
        CollectedItem[] answered =
        [
            new("Exact match", null, "https://openai.com/index/gpt-9-nova/?utm_source=gemini", null),
            new("Same site, one source", null, "https://techcrunch.com/2026/12/21/made-up-path", null),
            new("Same site, two sources", null, "https://theverge.com/made-up", null),
            new("Invented site", null, "https://not-a-real-news-site.test/story", null),
        ];
        string[] grounding =
        [
            "https://openai.com/index/gpt-9-nova/",
            "https://techcrunch.com/2026/12/21/real-article/",
            "https://www.theverge.com/ai/1", "https://www.theverge.com/ai/2",
        ];

        var kept = GroundedSearchMatcher.Match(answered, grounding);
        Assert.Equal(new[] { "Exact match", "Same site, one source" }, kept.Select(k => k.Title));
        Assert.Equal("https://techcrunch.com/2026/12/21/real-article/", kept[1].Url);
    }

    [Fact]
    public void Grounded_answer_json_is_read_through_code_fences()
    {
        const string answer = "Here you go:\n```json\n[{\"title\":\"A\",\"summary\":\"S\",\"url\":\"https://a.test/1\",\"published\":\"2026-12-21\"}," +
                              "{\"title\":\"\",\"url\":\"https://a.test/2\"}]\n```";
        var stories = GroundedSearchCollector.ParseStories(answer);
        var s = Assert.Single(stories);
        Assert.Equal("https://a.test/1", s.Url);
        Assert.Equal(new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc), s.PublishedAt);
        Assert.Empty(GroundedSearchCollector.ParseStories("no json here"));
    }

    [Fact]
    public void Grounding_sources_and_supports_are_read_from_the_gemini_response()
    {
        const string raw = """
            {"candidates":[{"content":{"parts":[{"text":"1. **OpenAI ships GPT-9 Nova** with a 24-hour mode."}]},
              "groundingMetadata":{
                "groundingChunks":[{"web":{"uri":"https://vertexaisearch.cloud.google.com/grounding-api-redirect/abc","title":"openai.com"}}],
                "groundingSupports":[{"segment":{"text":"1. **OpenAI ships GPT-9 Nova** with a 24-hour mode."},"groundingChunkIndices":[0]}]}}]}
            """;
        var answer = GroundedSearchCollector.ReadAnswer(raw);
        Assert.Equal(1, answer.SourceCount);
        var support = Assert.Single(answer.Supports);
        Assert.Equal(new[] { 0 }, support.ChunkIndices);

        // No JSON in the answer: the grounded sentence becomes the story, with the real link behind the redirect.
        var resolved = new Dictionary<string, string> { [answer.GroundingUris[0]] = "https://openai.com/index/gpt-9-nova/" };
        var item = Assert.Single(GroundedSearchCollector.FromSupports(answer, resolved));
        Assert.Equal("OpenAI ships GPT-9 Nova with a 24-hour mode.", item.Title);
        Assert.Equal("https://openai.com/index/gpt-9-nova/", item.Url);
    }
}
