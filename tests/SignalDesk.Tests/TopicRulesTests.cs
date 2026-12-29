using SignalDesk.Core.Domain;
using SignalDesk.Core.Radar;
using SignalDesk.Core.Topics;
using SignalDesk.Infrastructure.Telegram;
using SignalDesk.Infrastructure.Topics;

namespace SignalDesk.Tests;

/// <summary>Day 4: the pure rules of topic grouping, scoring, novelty and the Telegram card.</summary>
public class TopicRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 1, 0, 0, DateTimeKind.Utc);

    /// <summary>A unit vector pointing mostly along one axis, with a little of a second one.</summary>
    private static float[] Vec(int axis, int noiseAxis = -1, float noise = 0f)
    {
        var v = new float[16];
        v[axis] = 1f;
        if (noiseAxis >= 0) v[noiseAxis] = noise;
        return VectorMath.Normalize(v);
    }

    private static ClusterItem Item(string title, float[]? vector, int weight = 3, double hoursAgo = 2) =>
        new(TitleSimilarity.Normalize(title), vector, weight, Now.AddHours(-hoursAgo));

    [Fact]
    public void Three_copies_of_one_story_become_one_topic()
    {
        ClusterItem[] items =
        [
            Item("OpenAI launches GPT-9 Nova", Vec(0, 5, 0.10f), weight: 5),
            Item("Anthropic opens Claude Opus 6 to all", Vec(1)),
            Item("GPT-9 Nova is here: what developers get", Vec(0, 6, 0.15f), weight: 4),
            Item("Hacker News: GPT-9 Nova benchmarks thread", Vec(0, 7, 0.20f), weight: 3),
            Item("Google ships Gemini 4 Carbon in AI Studio", Vec(2)),
        ];
        var groups = TopicClustering.Cluster(items, vectorThreshold: 0.8, titleThreshold: 0.5);

        Assert.Equal(3, groups.Count);
        var nova = Assert.Single(groups, g => g.Contains(0));
        Assert.Equal(new[] { 0, 2, 3 }, nova.Order().ToArray());
    }

    [Fact]
    public void Two_repositories_stay_apart_but_a_report_can_join_one()
    {
        ClusterItem Repo(string title, float[] v, string url) => Item(title, v) with { Repository = TopicClustering.RepositoryOf(url) };
        ClusterItem[] items =
        [
            Repo("alpha: inference engine", Vec(0, 5, 0.10f), "https://github.com/a/alpha"),
            Repo("beta: GPT training", Vec(0, 6, 0.10f), "https://github.com/b/beta"),
            Repo("alpha releases 1.1", Vec(0, 7, 0.10f), "https://github.com/A/Alpha/releases/tag/v1.1"),
        ];
        var groups = TopicClustering.Cluster(items, 0.8, 0.5);
        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, g => g.Count == 2 && g.Contains(0) && g.Contains(2));
        Assert.Null(TopicClustering.RepositoryOf("https://github.com/features/copilot"));
        Assert.Null(TopicClustering.RepositoryOf("https://openai.com/index/x"));
    }

    [Fact]
    public void Without_embeddings_near_same_headlines_are_grouped()
    {
        ClusterItem[] items =
        [
            Item("OpenAI launches GPT-9 Nova with persistent mode", null),
            Item("OpenAI Launches GPT-9 Nova, Adds Persistent Mode", null),
            Item("Mistral releases a small coding model", null),
        ];
        var groups = TopicClustering.Cluster(items, 0.8, 0.5);
        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, g => g.Count == 2 && g.Contains(0) && g.Contains(1));
    }

    [Fact]
    public void Truncated_embeddings_are_unit_length()
    {
        var v = VectorMath.Truncate([3f, 4f, 12f, 99f], 2);
        Assert.Equal(2, v.Length);
        Assert.Equal(0.6f, v[0], 3);
        Assert.Equal(0.8f, v[1], 3);
    }

    // --- Novelty ---

    [Fact]
    public void A_topic_picked_in_the_last_14_days_gets_the_full_novelty_penalty()
    {
        var past = new[] { new PastTopic("OpenAI launches GPT-9 Nova", "", Vec(0), TopicStatus.Picked, Now.AddDays(-5)) };
        var (penalty, reason) = Novelty.Check("", Vec(0, 3, 0.1f), past, Now, 0.85, 0.5);
        Assert.Equal(1.0, penalty);
        Assert.Contains("picked", reason);
    }

    [Fact]
    public void A_card_shown_recently_but_not_picked_gets_half_the_penalty()
    {
        var past = new[] { new PastTopic("OpenAI launches GPT-9 Nova", "", Vec(0), TopicStatus.Skipped, Now.AddDays(-2)) };
        Assert.Equal(0.5, Novelty.Check("", Vec(0), past, Now, 0.85, 0.5).Penalty);
    }

    [Fact]
    public void Old_or_different_topics_carry_no_penalty()
    {
        var past = new[]
        {
            new PastTopic("OpenAI launches GPT-9 Nova", "", Vec(0), TopicStatus.Picked, Now.AddDays(-20)),
            new PastTopic("Something else", "", Vec(4), TopicStatus.Picked, Now.AddDays(-1)),
        };
        Assert.Equal(0, Novelty.Check("", Vec(0), past, Now, 0.85, 0.5).Penalty);
    }

    [Fact]
    public void Novelty_falls_back_to_titles_without_embeddings()
    {
        var key = TitleSimilarity.Normalize("OpenAI launches GPT-9 Nova with persistent mode");
        var past = new[] { new PastTopic("OpenAI launches GPT-9 Nova", key, null, TopicStatus.Picked, Now.AddDays(-1)) };
        Assert.Equal(1.0, Novelty.Check(key, null, past, Now, 0.85, 0.5).Penalty);
    }

    // --- Scoring ---

    private static readonly TopicSettings Weights = new() { WeightRecency = 20, WeightSources = 25, WeightDepth = 20, WeightFit = 20, WeightNovelty = 15 };

    private static TopicFacts Facts(double hoursAgo = 2, string[]? sources = null, int weight = 5, int? depth = 4,
        double penalty = 0, string text = "OpenAI ships an agents API for n8n workflow automation") =>
        new(Now.AddHours(-hoursAgo), sources ?? ["OpenAI News", "TechCrunch AI", "Hacker News (AI)"], weight, text, depth, "new API", penalty,
            penalty > 0 ? "like an earlier topic" : null);

    [Fact]
    public void Score_has_five_parts_with_reasons_and_stays_within_0_to_100()
    {
        var s = TopicScoring.Score(Facts(), Weights, ["agents", "n8n", "workflow", "automation"], Now);
        Assert.Equal(new[] { "Recency", "Sources", "Depth", "Audience fit", "Novelty" }, s.Parts.Select(p => p.Factor));
        Assert.InRange(s.Score, 70, 100);
        Assert.All(s.Parts, p => Assert.False(string.IsNullOrWhiteSpace(p.Reason)));
        Assert.Contains("3 sources", s.Parts[1].Reason);
        Assert.Contains("n8n", s.Parts[3].Reason);
    }

    [Fact]
    public void The_novelty_penalty_lowers_the_score_by_the_novelty_weight()
    {
        var fresh = TopicScoring.Score(Facts(), Weights, ["agents"], Now).Score;
        var repeat = TopicScoring.Score(Facts(penalty: 1.0), Weights, ["agents"], Now).Score;
        Assert.Equal(15, fresh - repeat);
    }

    [Fact]
    public void Older_single_source_shallow_topics_score_lower()
    {
        var strong = TopicScoring.Score(Facts(), Weights, ["agents"], Now).Score;
        var weak = TopicScoring.Score(Facts(hoursAgo: 40, sources: ["GitHub: new LLM repos"], weight: 2, depth: 1), Weights, ["agents"], Now).Score;
        Assert.True(strong - weak >= 30, $"{strong} vs {weak}");
    }

    [Fact]
    public void Keywords_come_from_settings_and_the_audience_without_filler_words()
    {
        var k = TopicScoring.Keywords(new TopicSettings { FocusKeywords = ["n8n", "Agents"] }, "Founders and developers automating with AI");
        Assert.Contains("n8n", k);
        Assert.Contains("agents", k);
        Assert.Contains("developers", k);
        Assert.Contains("automating", k);
        Assert.DoesNotContain("founders", k);
        Assert.DoesNotContain("and", k);
    }

    // --- Card links and Telegram ---

    private static NewsItem News(string url, int weight, string summary = "") => new()
    {
        Title = "x", Url = url, CanonicalUrl = UrlCanonicalizer.Canonicalize(url)!, MaxSourceWeight = weight, Summary = summary,
        PublishedAt = Now,
    };

    [Fact]
    public void Card_links_take_one_per_site_best_source_first_and_add_the_hacker_news_thread()
    {
        var links = TopicBuilder.LinksFor([
            News("https://techcrunch.com/a", 4),
            News("https://openai.com/index/nova/", 5),
            News("https://techcrunch.com/b", 4),
            News("https://github.com/x/y", 3, "120 points, 40 comments on Hacker News: https://news.ycombinator.com/item?id=42"),
        ]);
        Assert.Equal(new[] { "https://openai.com/index/nova/", "https://techcrunch.com/a", "https://github.com/x/y" }, links);

        var two = TopicBuilder.LinksFor([News("https://github.com/x/y", 3, "on Hacker News: https://news.ycombinator.com/item?id=42")]);
        Assert.Equal(new[] { "https://github.com/x/y", "https://news.ycombinator.com/item?id=42" }, two);

        // A story merged from two sites keeps both links.
        var merged = News("https://openai.com/index/nova/", 5);
        merged.AlsoUrls.Add("https://techcrunch.com/2026/12/nova");
        merged.AlsoUrls.Add("https://openai.com/index/nova?utm_source=hn");
        Assert.Equal(new[] { "https://openai.com/index/nova/", "https://techcrunch.com/2026/12/nova" }, TopicBuilder.LinksFor([merged]));
    }

    [Fact]
    public void Callback_data_round_trips_and_rejects_anything_else()
    {
        var id = Guid.NewGuid();
        var data = TopicCards.Buttons(id)[0].Select(b => b.CallbackData).ToList();
        Assert.All(data, d => Assert.True(d.Length <= 64));
        Assert.Equal((TopicCards.Pick, id), TopicCards.ParseCallback(data[0]));
        Assert.Null(TopicCards.ParseCallback("xx:" + id.ToString("N")));
        Assert.Null(TopicCards.ParseCallback("tp:not-a-guid"));
        Assert.Null(TopicCards.ParseCallback(null));
    }

    [Fact]
    public void Card_text_escapes_html_and_shows_the_score_parts()
    {
        var t = new Topic
        {
            Title = "<b>Fake</b> & real", WhatHappened = "A happened.", Score = 81,
            Links = ["https://www.openai.com/x?a=1&b=2"],
            Breakdown = """[{"factor":"Recency","points":18.5,"max":20,"reason":"newest report 2 h ago"}]""",
        };
        var html = TopicCards.Card(t, 1);
        Assert.Contains("&lt;b&gt;Fake&lt;/b&gt; &amp; real", html);
        Assert.Contains("href=\"https://www.openai.com/x?a=1&amp;b=2\"", html);
        Assert.Contains(">openai.com<", html);
        Assert.Contains("Recency 18.5/20", html);
        Assert.Contains("#1 · Interest 81", html);
    }

    [Theory]
    [InlineData("Perplexity opens its search API", true)]
    [InlineData("GPT-4o and o1 base models share perplexity despite reasoning gaps", false)]
    [InlineData("Perplexity scores fall as the perplexity of new models drops", false)]
    public void A_product_name_that_is_also_a_term_counts_only_as_the_product(string text, bool counts) =>
        Assert.Equal(counts, TopicScoring.MatchedKeywords(text, ["perplexity"]).Count == 1);
}
