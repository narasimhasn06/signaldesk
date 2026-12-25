using System.Net;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Media;
using SignalDesk.Core.Trust;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Research;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Tests;

/// <summary>Day 11: the rules behind the trust score. No network, no model.</summary>
public class TrustRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 25, 6, 0, 0, DateTimeKind.Utc);

    private static SheetPage Page(int n, string site, PageRole role, bool read = true, bool confirms = true) =>
        new(n, $"https://{site}/a", site, "A page", role, read, confirms, "");

    private static SheetFact[] Facts(int proven, int unproven = 0) =>
        [.. Enumerable.Range(0, proven).Select(i => new SheetFact($"fact {i}", "q", 1, "", false, true)),
         .. Enumerable.Range(0, unproven).Select(i => new SheetFact($"made up {i}", "q", 1, "", false, false))];

    private static int Trust(SheetPage[] pages, SheetFact[] facts, params string[] conflicts) =>
        TrustScoring.Score(new FactSheet(pages, facts, [], conflicts, Now)).Score;

    [Fact]
    public void Quotes_must_stand_in_the_page_word_for_word()
    {
        var page = Quotes.Normalize("Inferrax runs 95B MoE models in ~23 GiB of RAM, says the README.\nVersion 5.6 isn’t out yet.");
        Assert.True(Quotes.Found("runs 95B MoE models in ~23 GiB of RAM", page));
        Assert.True(Quotes.Found("Version 5.6 isn't out yet", page));
        Assert.False(Quotes.Found("runs 95B MoE models in ~13 GiB of RAM", page));   // one digit changed
        Assert.False(Quotes.Found("23 GiB", page));                                   // too short to prove anything
        Assert.False(Quotes.Found("Version 5 6 isn't out yet", page));
    }

    [Fact]
    public void A_fact_with_a_number_its_quote_does_not_have_is_not_proven()
    {
        var page = Quotes.Normalize("The engine runs large models on Apple Silicon with 23 GiB of memory.");
        Assert.True(Quotes.Proves("It needs 23 GiB of memory", "runs large models on Apple Silicon with 23 GiB of memory", page));
        Assert.False(Quotes.Proves("It is 55% faster", "The engine runs large models on Apple Silicon", page));
    }

    [Fact]
    public void An_official_source_plus_an_independent_outlet_passes_the_limit()
    {
        Assert.Equal(100, Trust([Page(1, "openai.com", PageRole.Original), Page(2, "techcrunch.com", PageRole.Report)], Facts(5)));
        // Two established outlets agree, and the original could not be opened.
        Assert.Equal(80, Trust([Page(1, "reuters.com", PageRole.Report), Page(2, "theverge.com", PageRole.Report), Page(3, "x.ai", PageRole.Unread, read: false, confirms: false)], Facts(5)));
    }

    [Fact]
    public void A_new_repository_nobody_else_confirmed_is_held_back()
    {
        var alone = Trust([Page(1, "github.com", PageRole.Original)], Facts(6));
        Assert.Equal(65, alone);
        Assert.InRange(alone, TrustScoring.DefaultMinTrust - TrustScoring.LookBand, TrustScoring.DefaultMinTrust - 1);
        // A forum thread or an unknown site doesn't lift it over the limit.
        Assert.Equal(65, Trust([Page(1, "github.com", PageRole.Original), Page(2, "news.ycombinator.com", PageRole.Report)], Facts(6)));
        Assert.Equal(75, Trust([Page(1, "github.com", PageRole.Original), Page(2, "vectorwire.ai", PageRole.Report)], Facts(6)));
    }

    [Fact]
    public void The_same_publisher_twice_is_not_independent_confirmation()
    {
        Assert.Equal(75, Trust([Page(1, "blog.google", PageRole.Original), Page(2, "blog.google", PageRole.Report)], Facts(5)));
        Assert.Equal("nvidia.com", SiteRecord.Publisher("blogs.nvidia.com"));
        Assert.Equal("bbc.co.uk", SiteRecord.Publisher("www.bbc.co.uk"));
    }

    [Fact]
    public void Unread_unproven_or_contradicting_sources_never_pass()
    {
        Assert.Equal(0, Trust([Page(1, "openai.com", PageRole.Unread, read: false, confirms: false)], []));
        Assert.Equal(0, Trust([Page(1, "openai.com", PageRole.Original, confirms: false)], []));
        Assert.True(Trust([Page(1, "openai.com", PageRole.Original), Page(2, "techcrunch.com", PageRole.Report)], Facts(0, 5)) < 80);
        Assert.Equal(TrustScoring.ConflictCap, Trust([Page(1, "openai.com", PageRole.Original), Page(2, "techcrunch.com", PageRole.Report)], Facts(5), "one says 10, the other 12"));
    }

    [Fact]
    public void Readable_text_keeps_the_article_and_drops_the_page_around_it()
    {
        var body = string.Join(" ", Enumerable.Repeat("The model runs on a laptop.", 40));
        var html = $"<html><head><title>Big &amp; small</title><script>var a='evil';</script></head><body><nav>Menu Home</nav><article><h1>News</h1><p>{body}</p><p>It&#39;s done.</p></article><footer>Cookies</footer></body></html>";
        var text = PageReader.ReadableText(html);
        Assert.Equal("Big & small", PageReader.TitleOf(html));
        Assert.Contains("It's done.", text);
        Assert.DoesNotContain("Menu", text);
        Assert.DoesNotContain("evil", text);
        Assert.DoesNotContain("Cookies", text);
    }

    [Theory]
    [InlineData("https://openai.com/index/x", true)]
    [InlineData("http://localhost/admin", false)]
    [InlineData("http://api:8080/api/shifts/start", false)]
    [InlineData("http://127.0.0.1/", false)]
    [InlineData("http://169.254.169.254/latest/meta-data", false)]
    [InlineData("http://[::1]/", false)]
    [InlineData("https://user:pw@example.com/", false)]
    [InlineData("https://example.com:8443/", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("https://db.internal/", false)]
    public void Only_public_web_addresses_are_opened(string url, bool ok) => Assert.Equal(ok, PageReader.TryPublic(url, out _));

    [Theory]
    [InlineData("10.0.0.5", false)]
    [InlineData("172.20.1.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("::ffff:10.0.0.5", false)]
    [InlineData("fd00::1", false)]
    [InlineData("8.8.8.8", true)]
    public void A_name_that_points_into_a_private_network_is_refused(string ip, bool ok) => Assert.Equal(ok, PageReader.IsPublic(IPAddress.Parse(ip)));

    [Fact]
    public void Robots_txt_is_respected()
    {
        var r = RobotsRules.Parse("User-agent: *\nDisallow: /private/\nAllow: /private/open\n\nUser-agent: BadBot\nDisallow: /", PageReader.Agent);
        Assert.True(r.Allows("/news/a"));
        Assert.False(r.Allows("/private/a"));
        Assert.True(r.Allows("/private/open/a"));
        Assert.False(RobotsRules.Parse("User-agent: *\nAllow: /\n\nUser-agent: SignalDesk-Echo\nDisallow: /", PageReader.Agent).Allows("/news"));
        Assert.True(RobotsRules.Parse("User-agent: *\nDisallow:", PageReader.Agent).Allows("/news"));
    }

    [Fact]
    public void Links_to_read_put_official_sites_first_and_leave_forums_out()
    {
        var chosen = TopicResearcher.Choose(["https://news.ycombinator.com/item?id=1", "https://vectorwire.ai/a", "https://techcrunch.com/a", "https://openai.com/a", "https://openai.com/b", "http://localhost/x"]);
        Assert.Equal(["https://openai.com/a", "https://techcrunch.com/a", "https://vectorwire.ai/a"], chosen);
    }

    [Fact]
    public void Echo_may_only_link_to_its_sources()
    {
        PackSource[] sources = [new(1, "https://github.com/erfanzar/inferrax", "GitHub", "t", "s", 5, false)];
        Draft D(string body) => new() { Channel = ContentChannel.LinkedIn, Body = body };
        Assert.Empty(FactChecker.Links(Guid.NewGuid(), [D("Sources:\nhttps://github.com/erfanzar/inferrax")], sources, Now));
        var bad = Assert.Single(FactChecker.Links(Guid.NewGuid(), [D("Sources:\nhttps://github.com/erfanzar/inferrex")], sources, Now));
        Assert.Equal(ClaimVerdict.Unsupported, bad.Verdict);
    }

    [Fact]
    public void The_credit_estimate_learns_from_what_the_account_was_charged()
    {
        Assert.Equal(135, MediaRules.MeasuredRate([], 135));
        Assert.Equal(242.6, MediaRules.MeasuredRate([(2169, 689, 6.1)], 135));   // the 24 Dec render: 1,519 estimated, 2,169 charged
        Assert.Equal(540, MediaRules.MeasuredRate([(50_000, 689, 6.1)], 135));   // something else used the account meanwhile
        Assert.Equal(135, MediaRules.MeasuredRate([(700, 689, 6.1)], 135));
    }

    [Fact]
    public void Times_are_shown_in_the_workspace_zone() =>
        Assert.Equal("25 Dec, 11:05 IST", TopicCards.WhenText(new DateTime(2026, 12, 25, 5, 35, 0, DateTimeKind.Utc), "Asia/Kolkata"));

    [Fact]
    public void Telegram_says_ready_or_what_to_check()
    {
        string Text(PackSignal s) => PackCards.Message("Ws", "T", new Draft { Body = "Post" }, [], new PublishCheck(PublishDecision.Publish, "ok"), PackStatus.AwaitingApproval, null, signal: s);
        Assert.StartsWith("✅ <b>Ready</b>", Text(new PackSignal(true, 92, [])));
        var check = Text(new PackSignal(false, 65, ["LinkedIn: \"for faster testing\" — No source says this."]));
        Assert.StartsWith("⚠️ <b>Check this</b>", check);
        Assert.Contains("faster testing", check);
    }
}
