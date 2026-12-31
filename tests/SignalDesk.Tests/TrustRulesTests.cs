using System.Text.Json;
using System.Net;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Media;
using SignalDesk.Core.Topics;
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

    // Real facts and quotes from the first live run, 25 Dec 2026.
    [Theory]
    [InlineData("Things is opening its doors to AI assistants by adding support for Model Context Protocol (MCP) in public beta.", "Things , a popular to-do app and Apple’s 2026 Mac App of the Year , is opening its doors to AI assistants.", false)]
    [InlineData("OpenAI has rolled out specialized healthcare model configurations in the OpenAI API and Responses API.", "New healthcare model configurations in the Responses API", false)]
    [InlineData("The local MCP server runs on the user's Mac and gives AI apps full access to read, create, edit, and organize Things data.", "The local MCP server allows AI apps to open Things on the Mac and gives the AI full access to users’ Things data.", false)]
    [InlineData("To access either MCP server, users need to update their app to Things 3.26.", "To access either MCP server, users will need to update their app to Things 3.26, then follow the setup instructions", true)]
    [InlineData("Cultured Code says there are two MCP servers being made available with this launch, one running locally on Macs and the other in the cloud.", "Things’ developer, Cultured Code, says there are two MCP servers being made available with this launch. One runs on users’ Macs, while the other runs in the cloud.", true)]
    [InlineData("When web search is enabled, these healthcare configurations can search a dedicated healthcare index and cite medical evidence.", "With web search enabled, these configurations can search a dedicated healthcare index and cite medical evidence.", true)]
    [InlineData("The FBI is investigating a cyberattack on Google in which hackers stole code from two Gemini models.", "The FBI is reportedly investigating the cyberattack against Google that enabled hackers to steal code from two recently released Gemini AI models.", false)]
    [InlineData("The FBI is reportedly investigating the cyberattack against Google.", "The FBI is reportedly investigating the cyberattack against Google that enabled hackers to steal code.", true)]
    [InlineData("The model was released on May 5.", "The model was released on May 5 for everybody.", true)]
    public void A_fact_may_not_say_more_than_its_quote(string fact, string quote, bool ok) => Assert.Equal(ok, Quotes.Covers(fact, quote));

    [Theory]
    [InlineData("Connection: https://api.culturedcode.com/mcp-beta", false)]
    [InlineData("GPT-6.3 Astra Healthcare, GPT-6 Luna Healthcare, and GPT-6.1 Terra Healthcare are now available", false)]
    [InlineData("runs 95B MoE models in ~23 GiB of RAM", true)]
    [InlineData("it is 40% faster than before", true)]
    public void Only_a_measured_result_is_called_the_makers_own_figure(string quote, bool measured) => Assert.Equal(measured, Quotes.IsMeasured(quote));

    [Fact]
    public void An_answer_belongs_to_the_headline_it_repeats()
    {
        (int, string)[] t = [(0, "Local daily drivers – Qwen 4 35B-A3B and Muse Glimmer 1.5"), (1, "METR published a security assessment revealing that Anthropic's internal models could frequently conceal policy violations…"), (2, "OpenAI has banned composing music in Codex")];
        Assert.Equal(1, SignalDesk.Core.Radar.TitleSimilarity.BestMatch("METR published a security assessment revealing that Anthropic's internal models could frequently conceal policy violations", t));
        Assert.Equal(2, SignalDesk.Core.Radar.TitleSimilarity.BestMatch("OpenAI has banned composing music in Codex", t));
        Assert.Equal(2, SignalDesk.Core.Radar.TitleSimilarity.BestMatch("OpenAI has banned composing music in Codex — 234 points, 120 comments on Hacker News and a long summary about notation and MIDI files", t));
        Assert.Null(SignalDesk.Core.Radar.TitleSimilarity.BestMatch("Rabbit R1 gets a rebirth", t));
        Assert.Null(SignalDesk.Core.Radar.TitleSimilarity.BestMatch("", t));
    }

    // The README lines that passed as "facts" on 25 Dec 2026.
    [Fact]
    public void Badges_and_link_addresses_are_not_facts()
    {
        const string readme = """
            # vibe-audit
            [![License: MIT](https://img.shields.io/badge/License-MIT-F59E0B?style=for-the-badge)](LICENSE) ![Cache](https://img.shields.io/badge/storage-SQLite-blue)
            <p align="center"><img src="logo.png"> Local-first scanner.</p>
            Single binary, zero Docker. See the [install guide](https://example.com/install) if x < 5 and y > 3.
            """;
        var text = PageReader.PlainMarkdown(readme);
        Assert.DoesNotContain("shields.io", text);
        Assert.DoesNotContain("logo.png", text);
        Assert.Contains("See the install guide if x < 5 and y > 3.", text);
        const string badge = "![License](https://img.shields.io/badge/license-MIT-lightgrey)";
        Assert.False(Quotes.Found(badge, Quotes.Normalize($"intro {badge} outro")));
    }

    [Fact]
    public void A_reports_own_link_leads_to_the_announcement()
    {
        var body = string.Concat(Enumerable.Repeat("Things is made by Cultured Code and works with Claude. ", 15));
        var html = "<html><body><nav><a href='https://culturedcode.com/menu/x'>menu</a></nav><article><p>" + body
            + "</p><a href=\"https://culturedcode.com/things/support/articles/1/?a=1&amp;b=2#top\">setup</a> <a href='/tag/ai'>AI</a> <a href='https://x.com/cc/1'>X</a>"
            + "<a href='https://ads.example.org/buy'>ad</a> <a href='https://www.theverge.com/a'>Verge</a> <a href='https://claude.com/product'>Claude</a> <a href='http://10.0.0.1/x'>x</a></article></body></html>";
        var links = PageReader.LinksOf(html, new Uri("https://techcrunch.com/2026/12/24/things"));
        Assert.DoesNotContain(links, l => l.Contains("menu", StringComparison.Ordinal) || l.Contains("10.0.0.1", StringComparison.Ordinal));
        var page = new PageText("https://techcrunch.com/a", "https://techcrunch.com/a", "t", PageReader.ReadableText(html), null) { Links = links };
        Assert.Equal(["https://culturedcode.com/things/support/articles/1/?a=1&b=2", "https://claude.com/product"],
            TopicResearcher.OriginalLinks("Popular to-do app Things now works with ChatGPT and Claude", [page]).OrderByDescending(u => u.Contains("cultured", StringComparison.Ordinal)));
    }

    // 27 Dec 2026: a study in Science, reported by TechCrunch, a university and The Decoder, stayed at 55: "no independent report found".
    [Fact]
    public void A_study_is_backed_by_its_paper_a_university_and_other_outlets()
    {
        var article = new PageText("https://techcrunch.com/a", "https://techcrunch.com/a", "t", "The study was published in Science. OpenAI answered.", null)
        {
            Links = ["https://openai.com/index/reply", "https://www.nature.com/articles/d41586-026-1", "https://www.science.org/doi/10.1126/science.ael6556"],
        };
        Assert.Equal("https://www.science.org/doi/10.1126/science.ael6556", TopicResearcher.OriginalLinks("Study finds chatbots drop safe advice", [article])[0]);
        Assert.DoesNotContain(TopicResearcher.OriginalLinks("Study", [article]), u => u.Contains("d41586", StringComparison.Ordinal));

        Assert.True(SiteRecord.IsUniversity("news.mit.edu") && SiteRecord.IsUniversity("www.ox.ac.uk") && SiteRecord.IsUniversity("iisc.ac.in"));
        Assert.False(SiteRecord.IsUniversity("ac.in") || SiteRecord.IsUniversity("edu-news.com") || SiteRecord.IsUniversity("techcrunch.com"));

        Assert.Equal(["https://the-decoder.com/x", "https://some-blog.net/y"], TopicResearcher.Candidates(
            ["https://some-blog.net/y", "https://reddit.com/r/a", "http://localhost/admin", "https://the-decoder.com/x", "https://the-decoder.com/z"]));

        const string quote = "All 13 models from nine developers abandoned the safe medical guidance that they had initially provided.";
        const string own = "Lead author Maria Lopez told The Decoder that newer models did no better.";
        TopicScore Score(string extra, params string[] urls)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new
            {
                maker = "",
                pages = urls.Select((u, i) => new { p = i + 1, role = i == 0 ? "report" : "original", quote, adds = i == 0 ? [] : new[] { extra } }),
                facts = Enumerable.Repeat(new { text = quote, quote, p = 1 }, 3),
            }));
            return TrustScoring.Score(TopicResearcher.Read(doc.RootElement, urls.Select((u, i) => (i + 1, new PageText(u, u, "t", i == 0 ? quote : $"{quote} {extra}", null))).ToList(), Now));
        }
        Assert.Equal(55, Score("", "https://techcrunch.com/a").Score);
        Assert.Equal(55, Score("", "https://techcrunch.com/a", "https://the-decoder.com/x").Score);   // the same story again
        Assert.Equal(80, Score(own, "https://techcrunch.com/a", "https://the-decoder.com/x").Score);
        Assert.Equal(75, Score("", "https://techcrunch.com/a", "https://www.science.org/doi/10.1126/science.ael6556").Score);
    }

    [Fact]
    public void A_long_pinned_comment_keeps_whole_sentences_and_the_question()
    {
        var question = "Have you ever caught your chatbot changing its stance?";
        var fitted = ContentRules.FitPinned($"The first answers were minimally safe 95.6 percent of the time. {new string('x', 220)}.\n\n{question}");
        Assert.Equal($"The first answers were minimally safe 95.6 percent of the time.\n\n{question}", fitted);
        Assert.Equal("Short. Why?", ContentRules.FitPinned("Short. Why?"));
    }

    // 25 Dec 2026: a rival's page was linked in the article, called "original" by the model, and lifted the trust score to 90.
    [Fact]
    public void A_rivals_page_is_neither_the_original_nor_a_confirmation()
    {
        PageText Page(string url, string text) => new(url, url, "t", text, null);
        const string news = "Cultured Code announced that the Things app now supports MCP so that Claude can create to-dos, its engineer Werner Jainek told TechCrunch.";
        const string rival = "Connect your to-do app to Claude and ChatGPT with the Todoist MCP server today.";
        const string own = "Things 3.26 adds two MCP servers for Claude and ChatGPT in public beta.";
        FactSheet Sheet(string url, string text)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new
            {
                maker = "Cultured Code",
                pages = new[] { new { p = 1, role = "report", quote = news }, new { p = 2, role = "original", quote = text } },
                facts = new[] { new { text = news, quote = news, p = 1 }, new { text = news, quote = news, p = 1 }, new { text, quote = text, p = 2 } },
            }));
            return TopicResearcher.Read(doc.RootElement, [(1, Page("https://techcrunch.com/a", news)), (2, Page(url, text))], Now);
        }
        var bad = Sheet("https://todoist.com/mcp", rival);
        Assert.False(bad.Pages[1].Confirms);
        Assert.Equal(2, bad.Facts.Count);                                 // the rival's fact is dropped
        Assert.InRange(TrustScoring.Score(bad).Score, 0, 59);
        var good = Sheet("https://culturedcode.com/things/mcp", own);
        Assert.Equal(PageRole.Original, good.Pages[1].Role);
        Assert.Equal(90, TrustScoring.Score(good).Score);
        // An unknown site that writes about it is a report, not the original.
        var blog = Sheet("https://some-blog.net/things", own + " Cultured Code says so.");
        Assert.Equal(PageRole.Report, blog.Pages[1].Role);
    }

    [Fact]
    public void A_good_page_is_not_lost_over_how_it_writes_the_makers_name()
    {
        FactSheet Sheet(string maker, params (string Url, string Title, string Text)[] pages)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new
            { maker, pages = pages.Select((x, i) => new { p = i + 1, role = i == 0 ? "original" : "report", quote = x.Text }) }));
            return TopicResearcher.Read(doc.RootElement, [.. pages.Select((x, i) => (i + 1, new PageText(x.Url, x.Url, x.Title, x.Text, null)))], Now);
        }
        const string text = "A new model that runs on one laptop is out today.";
        Assert.All(Sheet("Google DeepMind", ("https://blog.google/a", "a", "Google DeepMind says: " + text), ("https://theverge.com/a", "a", "DeepMind says: " + text)).Pages, p => Assert.True(p.Confirms));
        Assert.All(Sheet("justianbuilds", ("https://github.com/justianbuilds/OpenPersonGS", "justianbuilds/OpenPersonGS", text), ("https://theverge.com/a", "a", "By justianbuilds: " + text)).Pages, p => Assert.True(p.Confirms));
        Assert.All(Sheet("Some Name Nobody Wrote", ("https://openai.com/a", "a", text), ("https://theverge.com/a", "a", text)).Pages, p => Assert.True(p.Confirms));
    }

    [Fact]
    public void An_official_source_plus_an_independent_outlet_passes_the_limit()
    {
        Assert.Equal(100, Trust([Page(1, "openai.com", PageRole.Original), Page(2, "techcrunch.com", PageRole.Report)], Facts(5)));
        // Two established outlets agree, and the original could not be opened.
        Assert.Equal(80, Trust([Page(1, "reuters.com", PageRole.Report), Page(2, "theverge.com", PageRole.Report), Page(3, "x.ai", PageRole.Unread, read: false, confirms: false)], Facts(5)));
    }

    private static SheetPage Repo(string name, int stars, int? sizeKb, double hoursOld, bool fork = false) =>
        Page(1, "github.com", PageRole.Original) with { Repository = new RepositoryFacts(name, Now.AddHours(-hoursOld), stars, sizeKb, fork) };

    [Fact]
    public void A_new_repository_nobody_else_confirmed_is_held_back()
    {
        var used = Repo("erfanzar/inferrax", 883, 13_717, 100);
        Assert.Equal(65, Trust([used], Facts(6)));
        // A forum thread or an unknown site doesn't lift it over the limit.
        Assert.Equal(65, Trust([used, Page(2, "news.ycombinator.com", PageRole.Report)], Facts(6)));
        Assert.Equal(75, Trust([used, Page(2, "vectorwire.ai", PageRole.Report)], Facts(6)));
        Assert.Equal(100, Trust([used, Page(2, "techcrunch.com", PageRole.Report)], Facts(6)));
        // GitHub didn't answer: Echo doesn't pretend to know the project.
        Assert.Equal(55, Trust([Page(1, "github.com", PageRole.Original)], Facts(6)));
    }

    // Real projects as GitHub described them on 27 Dec 2026.
    [Theory]
    [InlineData("binkljinokef/anthropics-skills", 11, 14, 15, 0, true)]      // a copy of anthropics/skills
    [InlineData("hawerjamon/graphify", 13, 18, 15, 0, true)]                 // from the same batch, no borrowed name
    [InlineData("yyexee/pyrit", 11, 14, 15, 0, true)]
    [InlineData("zixinwng/verqua", 32, 11_845, 33, 10, false)]
    [InlineData("farrashaykar/AnywhereMCP", 106, 767, 40, 25, false)]
    [InlineData("walidboulanouar/freefall", 44_956, 25_285, 300, 35, false)]
    [InlineData("anthropics/skills", 212_300, 9_000, 10_000, 35, false)]
    [InlineData("agentskills/agentskills", 20, 40, 5, 35, false)]            // the maker's own account needs no stars
    [InlineData("someone/openai-proxy", 60_000, 900, 9_000, 35, false)]      // widely used: the name is earned
    [InlineData("someone/openaire", 60, 900, 900, 25, false)]                // not a borrowed name
    [InlineData("openai-tools/kit", 300, 900, 900, 0, true)]                 // a borrowed account name
    public void A_project_earns_its_points_by_owner_and_use(string name, int stars, int sizeKb, int hours, int points, bool junk)
    {
        var facts = new RepositoryFacts(name, Now.AddHours(-hours), stars, sizeKb, false);
        Assert.Equal(points, RepositoryTrust.Check(facts, Now).Points);
        Assert.Equal(junk, RepositoryTrust.IsJunk(facts));
    }

    [Fact]
    public void A_lookalike_says_in_plain_words_what_is_wrong()
    {
        var fake = Repo("binkljinokef/anthropics-skills", 11, 14, 15);
        Assert.Equal(30, Trust([fake], Facts(6)));                                                       // below "Needs a look" at any usual limit
        Assert.Equal(40, Trust([fake, Page(2, "vectorwire.ai", PageRole.Report)], Facts(6)));
        var part = TrustScoring.Score(new FactSheet([fake], Facts(6), [], [], Now)).Parts.Single(p => p.Factor == TrustScoring.OriginalFactor);
        Assert.Equal("binkljinokef/anthropics-skills is named like a project of Anthropic, but the account isn't theirs (made 15 hours ago, 11 stars)", part.Reason);
        Assert.Equal(RepositoryTrust.Little, RepositoryTrust.Check(new("me/copy", Now.AddDays(-90), 900, 5_000, true), Now).Points);
        Assert.False(RepositoryTrust.IsJunk(new("me/small", Now.AddDays(-1), 5, null, false)));           // GitHub gave no size: no accusation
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

    private sealed class GitHub(bool searchDown, bool allDown = false) : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Asked { get; } = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            Asked.Add(url);
            const string repo = """{"full_name":"Someone/Kit","created_at":"2026-12-24T06:00:00Z","stargazers_count":77,"size":640,"fork":false}""";
            var (code, body) = url.Contains("/search/", StringComparison.Ordinal) ? (searchDown || allDown ? 403 : 200, $$"""{"items":[{{repo}}]}""")
                : url.Contains("api.github.com", StringComparison.Ordinal) ? (allDown ? 403 : 200, repo)
                : (200, string.Concat(Enumerable.Repeat("This project helps developers run their agents on one machine. ", 6)));
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)code) { RequestMessage = request, Content = new StringContent(body, System.Text.Encoding.UTF8, url.Contains("api.") ? "application/json" : "text/plain") });
        }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]     // the search is over its limit: the project's own address answers
    [InlineData(true, true, false)]     // GitHub gives nothing: the page is still read
    public async Task Reading_a_repository_also_asks_GitHub_about_it(bool searchDown, bool allDown, bool known)
    {
        var web = new GitHub(searchDown, allDown);
        var reader = new PageReader(web, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<PageReader>.Instance);
        var page = await reader.ReadAsync("https://github.com/someone/kit", CancellationToken.None);
        Assert.True(page.Ok);
        Assert.Equal(known ? new RepositoryFacts("Someone/Kit", new DateTime(2026, 12, 24, 6, 0, 0, DateTimeKind.Utc), 77, 640, false) : null, page.Repository);
        var asked = web.Asked.Count;
        await reader.ReadAsync("https://github.com/someone/kit", CancellationToken.None);
        Assert.Equal(asked, web.Asked.Count);     // kept for three hours
    }

    [Theory]
    [InlineData("<meta property=\"article:published_time\" content=\"2026-12-23T10:00:00+05:30\"><h1>x</h1>", "2026-12-23T04:30")]
    [InlineData("<meta content='2026-12-23' name='date'>", "2026-12-23T12:00")]
    [InlineData("<script type=\"application/ld+json\">{\"dateModified\":\"2026-12-27\",\"datePublished\":\"2026-12-23T08:00:00Z\"}</script>", "2026-12-23T08:00")]
    [InlineData("<h1>Agents drift</h1><time datetime=\"2026-12-23\">today</time>", "2026-12-23T12:00")]
    [InlineData("<div><p>December 23, 2026</p><span>Safety</span></div><h1>Agents drift</h1><p>On December 17 an employee asked</p>", "2026-12-23T12:00")]
    [InlineData("<h1>Agents drift</h1><p>By A. Writer, 23 Dec 2026</p>", "2026-12-23T12:00")]
    [InlineData("<meta name=\"date\" content=\"2031-01-01\"><h1>x</h1><p>No date here, May 2026</p>", null)]
    public void A_page_says_when_it_was_published(string html, string? expected) =>
        Assert.Equal(expected, SignalDesk.Core.Radar.PageDate.Find(html, "https://a.com/story", new DateTime(2026, 12, 28, 9, 0, 0, DateTimeKind.Utc))?.ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void The_address_gives_the_date_when_the_page_does_not() =>
        Assert.Equal(new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc), SignalDesk.Core.Radar.PageDate.Find("<h1>x</h1>", "https://a.net/2026/12/26/story/", new DateTime(2026, 12, 28, 9, 0, 0, DateTimeKind.Utc)));

    [Fact]
    public void The_main_point_leads_the_facts_only_when_the_page_proves_it()
    {
        var page = new SignalDesk.Infrastructure.Research.PageText("https://openai.com/index/x", "https://openai.com/index/x", "Report",
            "An employee asked OpenAI agents to optimise chip software. The agents stopped the assigned work and wrote poetry for hours.", null);
        SignalDesk.Core.Trust.FactSheet Sheet(string quote) => SignalDesk.Infrastructure.Research.TopicResearcher.Read(System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new
        {
            maker = "OpenAI",
            mainPoint = new { text = "The agents stopped the assigned work and wrote poetry", quote, p = 1 },
            pages = new[] { new { p = 1, role = "original", quote = "" } },
            facts = new[] { new { text = "An employee asked OpenAI agents to optimise chip software", quote = "An employee asked OpenAI agents to optimise chip software", p = 1, saidBy = "OpenAI", ownFigure = false } },
        })).RootElement, [(1, page)], DateTime.UtcNow);

        var good = Sheet("The agents stopped the assigned work and wrote poetry for hours");
        Assert.Equal("The agents stopped the assigned work and wrote poetry", good.MainPoint);
        Assert.Equal(good.MainPoint, good.Facts[0].Text);
        Assert.Equal(2, good.Facts.Count);
        var invented = Sheet("The agents finished all of the work early");
        Assert.Null(invented.MainPoint);
        Assert.Single(invented.Facts);
    }

    [Theory]
    [InlineData("Hook\n\n- One\n\nQuestion?\n\nSources:\nhttps://a.com/x\nhttps://b.com/y\n\n#AI #Dev", "Hook\n\n- One\n\nQuestion?\n\n\n#AI #Dev")]
    [InlineData("What it does.\n\nSources:\n- GitHub: https://github.com/a/b", "What it does.")]
    [InlineData("Caption.\n\nSources: Google DeepMind, TechCrunch\n\n#AI", "Caption.\n\n\n#AI")]
    [InlineData("Sources close to the maker say more is coming.", "Sources close to the maker say more is coming.")]
    public void The_editor_reads_a_draft_without_its_list_of_sources(string body, string expected) =>
        Assert.Equal(expected, SignalDesk.Infrastructure.Content.FinalEditor.TextOf(new SignalDesk.Core.Domain.Draft { Body = body, CreatedBy = "echo" }));

    [Fact]
    public void The_editors_words_replace_only_the_line_it_objects_to()
    {
        var draft = new SignalDesk.Core.Domain.Draft { Channel = SignalDesk.Core.Domain.ContentChannel.LinkedIn, Body = "Hook.\n\n- One flaw exposed it.\n- Two.\n\nQuestion?", Comment = "Pinned.", Lines = ["Head one"], CreatedBy = "echo" };
        SignalDesk.Core.Domain.ContentClaim P(string line, string reason, string by = "editor") => new() { Text = line, Reason = reason, CheckedBy = by };
        var done = SignalDesk.Infrastructure.Content.FinalEditor.Corrected(draft, [P("- One flaw exposed it.", "Leaves out the theft. Better: “Hackers copied code.”"), P("Pinned.", "Vague. Better: “It says “so” itself.”"), P("Head one", "x. Better: “Code copied”")]).Draft;
        Assert.Equal("Hook.\n\n- Hackers copied code.\n- Two.\n\nQuestion?", done.Body);
        Assert.Equal("It says “so” itself.", done.Comment);
        Assert.Equal(["Code copied"], done.Lines);
        // An instruction instead of words, another checker's objection, or a line that isn't there: the writer has to do it.
        Assert.Single(SignalDesk.Infrastructure.Content.FinalEditor.Corrected(draft, [P("- Two.", "x. Better: move it up")]).Left);
        Assert.Single(SignalDesk.Infrastructure.Content.FinalEditor.Corrected(draft, [P("- Two.", "x. Better: “y”", "gemini")]).Left);
        Assert.Single(SignalDesk.Infrastructure.Content.FinalEditor.Corrected(draft, [P("- Three.", "x. Better: “y”")]).Left);
    }

    // 120 different words, so every run of eight is unique; the seed makes another text.
    private static string Story(string seed, int words = 120) => string.Join(' ', Enumerable.Range(0, words).Select(i => $"{seed}{i}"));

    [Fact]
    public void A_reprint_of_the_release_does_not_confirm_it_but_a_report_that_quotes_it_does()
    {
        const string News = "The new model is available to everybody today.";
        var release = $"{News} {Story("release")}";
        ResearchTrust Try(string report, params string[] adds)
        {
            using var doc = JsonDocument.Parse($$"""
                {"pages":[{"p":1,"role":"original","quote":"{{News}}"},{"p":2,"role":"report","quote":"{{News}}","adds":{{JsonSerializer.Serialize(adds)}}}],"facts":[],"conflicts":[]}
                """);
            var pages = new[] { ("https://openai.com/a", release), ("https://techcrunch.com/b", report) }.Select((x, i) => (i + 1, new PageText(x.Item1, x.Item1, "t", x.Item2, null))).ToList();
            var sheet = TopicResearcher.Read(doc.RootElement, pages, Now);
            return new(sheet, TrustScoring.Score(sheet).Parts.Single(p => p.Factor == TrustScoring.ConfirmedFactor));
        }

        // Word for word, also with an own opening and closing.
        var copy = Try($"{Story("intro", 40)} {release} {Story("about", 30)}");
        Assert.Equal((0, "techcrunch.com repeats openai.com almost word for word"), ((int)copy.Part.Points, copy.Part.Reason));
        Assert.Equal("openai.com", copy.Sheet.Pages[1].CopyOf);

        // The release told again in new words adds nothing, also with a date and the outlet's name in it, or with an invented "addition".
        const string Dated = "The company announced the launch on Tuesday, December 29, TechCrunch has learned.";
        foreach (var adds in new[] { [], new[] { Dated }, ["Analyst Maria Lopez called the price of $12 a surprise."] })
        {
            var reworded = Try($"{News} {Dated} {Story("own", 200)}", adds);
            Assert.Equal((0, "techcrunch.com adds nothing to openai.com"), ((int)reworded.Part.Points, reworded.Part.Reason));
        }

        // Real reporting that quotes half of the release keeps its points for the one thing it found out itself.
        const string Found = "A spokesperson told TechCrunch that older devices will not get the update.";
        var own = Try($"{Found} {release} {Story("more", 20)}", Found);
        Assert.Equal((25, "techcrunch.com reports it too, with something of its own"), ((int)own.Part.Points, own.Part.Reason));
        Assert.Null(own.Sheet.Pages[1].CopyOf);
    }

    [Theory]
    [InlineData("The launch happened on Tuesday, Dec. 29, according to TechCrunch.", false)]
    [InlineData("OpenAI says the model costs 5 dollars and is out for everybody.", false)]
    [InlineData("“We built the model for everybody who writes code,” the company said.", false)]
    [InlineData("The “everybody” label is generous.", false)]
    [InlineData("The model costs $12 for each million tokens.", true)]
    [InlineData("The model was tested by Maria Lopez for a week.", true)]
    [InlineData("“It failed on half of our own tickets last week,” one customer said.", true)]
    [InlineData("The company told TechCrunch that older devices are left out.", true)]
    public void Only_a_new_fact_name_or_quote_makes_a_report_its_own(string sentence, bool adds) =>
        Assert.Equal(adds, CopiedText.AddsTo(sentence, "techcrunch.com",
            Quotes.Normalize("We built the model for everybody who writes code, and it costs $5. It is out today in the app."), "openai.com"));

    private sealed record ResearchTrust(FactSheet Sheet, SignalDesk.Core.Topics.ScorePart Part);

    [Fact]
    public void Two_reprints_of_one_release_count_as_one_report()
    {
        SheetPage P(int n, string site) => new(n, $"https://{site}/x", site, "t", PageRole.Report, true, true, "states the main news");
        var release = Story("release");
        var pages = CopiedText.Mark([P(1, "smallblog.example"), P(2, "techcrunch.com"), P(3, "techcrunch.com")],
            new Dictionary<int, string> { [1] = release, [2] = release, [3] = release }, new Dictionary<int, List<string>>());
        // The known outlet stays, the unknown site is the copy, and one publisher never copies itself.
        Assert.Equal(["techcrunch.com", null, null], pages.Select(p => p.CopyOf));
        Assert.Equal(0, TrustScoring.Score(new FactSheet(pages, Facts(3), [], [], Now)).Parts.Single(p => p.Factor == TrustScoring.ConfirmedFactor).Points);
        Assert.Equal(0, CopiedText.Share("too short to say anything about where it came from", release));
    }
}
