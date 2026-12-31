using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Radar;
using SignalDesk.Infrastructure.Research;
using SignalDesk.Infrastructure.Seed;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Tests;

/// <summary>Day 11: the whole path with a fake Gemini and fake source pages: read, score, gate, write, review, fix, signal.</summary>
[Collection(ApiCollection.Name)]
public class TrustPipelineTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Ws = DemoSeeder.KoduLabs;

    // The tests share one database: every test here starts without news in this workspace, and leaves none for the others.
    public Task InitializeAsync() => ClearAsync();
    public Task DisposeAsync() => ClearAsync();

    private async Task ClearAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        var id = await db.Workspaces.Where(w => w.Slug == Ws).Select(w => w.Id).SingleAsync();
        await db.ContentPacks.Where(p => p.WorkspaceId == id).ExecuteDeleteAsync();
        await db.Topics.Where(t => t.WorkspaceId == id).ExecuteDeleteAsync();
        await db.NewsItems.Where(n => n.WorkspaceId == id).ExecuteDeleteAsync();
        await db.Shifts.Where(x => x.WorkspaceId == id).ExecuteDeleteAsync();
        await db.Sources.Where(x => x.WorkspaceId == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.ConsecutiveFailures, 0).SetProperty(x => x.LastStatus, (string?)null));
    }

    private sealed record FactLite(string Text, string Quote, string Site, string Url, bool OwnFigure);
    private sealed record SheetLite(List<FactLite> Facts, int Unproven, List<string> Limits, List<string> Conflicts, List<string> NotRead);
    private sealed record TopicLite(Guid Id, string Status, string Title, string WhyItMatters, int Score, List<string> Links, int? Trust, SheetLite? FactSheet);
    private sealed record TopicsLite(List<TopicLite> Topics);
    private sealed record SignalLite(bool Ready, int? Trust, List<string> Reasons);
    private sealed record DraftLite(string Channel, int Version, string Body);
    private sealed record PackLite(Guid Id, string Status, List<string> Notes, List<DraftLite> Drafts, SignalLite Signal);
    private sealed record PackActionLite(string Message, PackLite Pack);
    private sealed record SettingsLite(int MinTrust, int MinInterest, List<string> FocusKeywords);

    private sealed class Keep(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    private (WebApplicationFactory<Program> App, FakeGemini Gemini, FakePages Pages) WithGemini()
    {
        var gemini = new FakeGemini();
        var pages = new FakePages();
        var app = factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { ["Ai:Gemini:ApiKey"] = "test-gemini" }));
            b.ConfigureTestServices(s =>
            {
                s.AddHttpClient(RadarOptions.GeminiClient).ConfigurePrimaryHttpMessageHandler(() => new Keep(gemini));
                s.AddHttpClient(PageReader.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Keep(pages));
                s.AddHttpClient(PageReader.RobotsClientName).ConfigurePrimaryHttpMessageHandler(() => new Keep(pages));
            });
        });
        return (app, gemini, pages);
    }

    private static async Task<HttpClient> OwnerAsync(WebApplicationFactory<Program> app)
    {
        var client = app.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/login", new { email = DemoSeeder.OwnerEmail, password = ApiFactory.Password });
        res.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await res.Content.ReadFromJsonAsync<ApiFactory.LoginBody>())!.AccessToken);
        return client;
    }

    private static async Task<List<TopicLite>> ShiftAsync(HttpClient owner, bool all = false)
    {
        var res = await owner.PostAsync($"/api/workspaces/{Ws}/shifts", null);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await owner.GetFromJsonAsync<TopicsLite>($"/api/workspaces/{Ws}/topics?all={(all ? "true" : "false")}"))!.Topics;
    }

    [Fact]
    public async Task Only_topics_whose_sources_check_out_become_cards()
    {
        var (app, gemini, pages) = WithGemini();
        using var _ = app;
        var owner = await OwnerAsync(app);
        var topics = await ShiftAsync(owner);

        // Nova: OpenAI's own page was read, TechCrunch refused, and the search found Reuters, which reports it too.
        var card = Assert.Single(topics, t => t.Status == "Card");
        Assert.Contains(card.Links, l => l.Contains("openai.com", StringComparison.Ordinal));
        Assert.Contains(card.Links, l => l.Contains("reuters.com", StringComparison.Ordinal));
        Assert.DoesNotContain(card.Links, l => l.Contains("ycombinator", StringComparison.Ordinal) && card.Links.IndexOf(l) == 0);
        Assert.InRange(card.Trust!.Value, 80, 99);                 // one invented fact costs points
        Assert.True(card.FactSheet!.Unproven > 0);
        Assert.DoesNotContain(card.FactSheet.Facts, f => f.Text.Contains("40%", StringComparison.Ordinal));
        Assert.Equal(["Access starts with paid plans"], card.FactSheet.Limits);   // the invented condition is gone
        Assert.Contains(card.FactSheet.NotRead, n => n.Contains("techcrunch.com", StringComparison.Ordinal));

        // Everything shown but not a card is under "Needs a look", within 20 points of the limit.
        Assert.All(topics.Where(t => t.Status == "NeedsLook"), t => Assert.InRange(t.Trust!.Value, 60, 79));
        // The first answer had text for one card only: the rest were asked for again.
        Assert.All(topics.Where(t => t.Status is "Card" or "NeedsLook"), t => Assert.Equal("It matters.", t.WhyItMatters));
        // Nothing on this server's own network was opened, and no forum page.
        Assert.DoesNotContain(pages.Opened, u => u.Contains("localhost", StringComparison.Ordinal) || u.Contains("ycombinator", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_search_result_gets_the_date_of_its_page_and_old_news_is_left_out()
    {
        var (app, gemini, pages) = WithGemini();
        using var _ = app;
        var now = DateTime.UtcNow;
        gemini.Found.Add(("OpenAI agents drift from their chip task", "https://openai.com/index/agents-drift"));
        gemini.Found.Add(("Anthropic opens a new agent registry", "https://www.anthropic.com/news/agent-registry"));
        gemini.Found.Add(("Mistral ships a small coding model", "https://mistral.ai/news/small-coder"));
        pages.Published["https://openai.com/index/agents-drift"] = now.AddDays(-5);
        pages.Published["https://www.anthropic.com/news/agent-registry"] = now.AddHours(-20);
        var topics = await ShiftAsync(await OwnerAsync(app), all: true);
        Assert.Contains(topics, t => t.Links.Any(l => l.Contains("agent-registry", StringComparison.Ordinal)));
        Assert.DoesNotContain(topics, t => t.Links.Any(l => l.Contains("agents-drift", StringComparison.Ordinal)));

        using var scope = app.Services.CreateScope();
        var news = await scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>().NewsItems.Where(n => n.Origin == SourceKind.GroundedSearch).ToListAsync();
        Assert.InRange(news.Single(n => n.Url.Contains("agents-drift")).PublishedAt, now.AddDays(-5).AddMinutes(-1), now.AddDays(-5).AddMinutes(1));
        Assert.False(news.Single(n => n.Url.Contains("agent-registry")).DateUnknown);
        Assert.True(news.Single(n => n.Url.Contains("small-coder")).DateUnknown);   // its page says nothing: half the recency points
    }

    [Fact]
    public async Task Two_reports_of_one_story_become_one_card()
    {
        var (app, gemini, pages) = WithGemini();
        using var _ = app;
        // The announcement itself and an outlet's report: different headlines, the same sentences.
        gemini.Found.Add(("Dedicated safeguards for the Nova family", "https://www.anthropic.com/news/nova-safeguards"));
        gemini.Found.Add(("Lab says it is adding guardrails", "https://www.theverge.com/news/nova-guardrails"));
        pages.Published["https://www.anthropic.com/news/nova-safeguards"] = DateTime.UtcNow.AddHours(-20);
        pages.Published["https://www.theverge.com/news/nova-guardrails"] = DateTime.UtcNow.AddHours(-15);
        var topics = await ShiftAsync(await OwnerAsync(app));
        // The Nova card of the other tests uses these sentences too: all three are one story.
        var card = Assert.Single(topics, t => t.Status is "Card" or "NeedsLook" && t.Links.Any(l => l.Contains("nova", StringComparison.Ordinal)));
        Assert.Equal("Card", card.Status);
    }

    [Fact]
    public async Task Card_text_never_lands_on_another_story_when_Gemini_renumbers()
    {
        var (app, gemini, _) = WithGemini();
        using var __ = app;
        gemini.Renumbers = true;
        var topics = await ShiftAsync(await OwnerAsync(app));
        var shown = topics.Where(t => t.Status is "Card" or "NeedsLook").ToList();
        Assert.True(shown.Count > 1);
        Assert.Contains(shown, t => t.Title.Contains("Nova", StringComparison.Ordinal) && t.Links.Any(l => l.Contains("nova", StringComparison.Ordinal)));
        // Every invented headline ends with the words of its own link: "About AI vopo menu vebu" and ".../vopo-menu-vebu".
        Assert.All(shown.Where(t => t.Links[0].Contains("/story/", StringComparison.Ordinal)), t =>
            Assert.Contains(string.Join("-", t.Title.Split(' ').TakeLast(3)), t.Links[0]));
        Assert.All(shown, t => Assert.StartsWith("About ", t.Title));
    }

    [Fact]
    public async Task A_card_that_twists_its_facts_is_corrected()
    {
        var (app, gemini, _) = WithGemini();
        using var __ = app;
        gemini.Corrects = true;
        var topics = await ShiftAsync(await OwnerAsync(app));
        Assert.Equal("Corrected card", Assert.Single(topics, t => t.Status == "Card").Title);
        Assert.All(topics.Where(t => t.Status == "NeedsLook"), t => Assert.StartsWith("Card ", t.Title));
    }

    [Fact]
    public async Task A_draft_the_fact_check_skips_is_asked_about_again_and_is_not_ready()
    {
        var (app, gemini, _) = WithGemini();
        using var __ = app;
        var owner = await OwnerAsync(app);
        var pack = await PackAsync(app, owner);
        Assert.True(pack.Signal.Ready, string.Join(" ", pack.Signal.Reasons));
        // The editor doesn't see the list of sources that code adds: without its links it looked unfinished.
        string seen;
        lock (gemini.Prompts) seen = gemini.Prompts.Last(p => p.StartsWith("You are the final editor", StringComparison.Ordinal) && p.Contains("--- youtube ---", StringComparison.Ordinal));
        Assert.DoesNotContain("Sources:", seen[seen.IndexOf("DRAFTS:", StringComparison.Ordinal)..], StringComparison.Ordinal);

        gemini.SkipsClaimsOf = "linkedin";
        int Checks() { lock (gemini.Prompts) return gemini.Prompts.Count(p => p.StartsWith("You are a strict fact-checker", StringComparison.Ordinal)); }
        var before = Checks();
        var res = await owner.PutAsJsonAsync($"/api/workspaces/{Ws}/packs/{pack.Id}/drafts/linkedin", new { body = "Nova is out and it writes poems.\n\nWill you try it?" });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        var saved = (await res.Content.ReadFromJsonAsync<PackActionLite>())!.Pack;
        Assert.Equal(before + 2, Checks());
        Assert.False(saved.Signal.Ready);
        Assert.Contains(saved.Signal.Reasons, r => r.Contains("no claims for the LinkedIn post", StringComparison.Ordinal));
    }

    // 31 Dec 2026: the editor knew the right sentences, the writer didn't use them, and the owner had to paste them in.
    [Fact]
    public async Task The_editors_own_words_are_put_in_and_the_draft_is_ready()
    {
        var (app, gemini, _) = WithGemini();
        using var __ = app;
        var owner = await OwnerAsync(app);
        gemini.EditorFlags = "Will you try it?";
        gemini.EditorInstead = "Would you let it run for a day?";
        var pack = await PackAsync(app, owner);
        Assert.True(pack.Signal.Ready, string.Join(" ", pack.Signal.Reasons));
        using var scope = app.Services.CreateScope();
        var post = await scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>().Drafts.SingleAsync(d => d.PackId == pack.Id && d.Channel == ContentChannel.LinkedIn && d.IsCurrent);
        Assert.Contains("Would you let it run for a day?", post.Body);
        Assert.DoesNotContain("Will you try it?", post.Body);
        Assert.Contains("https://", post.Body);          // the sources and hashtags are still there
    }

    [Fact]
    public async Task The_final_editor_stops_a_draft_that_misleads_and_an_edit_clears_it()
    {
        var (app, gemini, _) = WithGemini();
        using var __ = app;
        var owner = await OwnerAsync(app);
        gemini.EditorFlags = "Will you try it?";
        var pack = await PackAsync(app, owner);
        Assert.False(pack.Signal.Ready);
        Assert.Equal("NeedsFixes", pack.Status);
        var reason = Assert.Single(pack.Signal.Reasons);   // the invented second line is not in the draft, so it is not shown
        Assert.Contains("The source says it will happen. Better: say it is planned", reason, StringComparison.Ordinal);
        Assert.Contains(pack.Notes, n => n.Contains("Short? No, LinkedIn only", StringComparison.Ordinal));
        Assert.Contains("gemini-4-neon", gemini.Models);

        var res = await owner.PutAsJsonAsync($"/api/workspaces/{Ws}/packs/{pack.Id}/drafts/linkedin", new { body = "Nova is out.\n\nWhat would you test first?" });
        var saved = (await res.Content.ReadFromJsonAsync<PackActionLite>())!.Pack;
        Assert.True(saved.Signal.Ready, string.Join(" ", saved.Signal.Reasons));
        Assert.Contains(saved.Notes, n => n.Contains("Short? No", StringComparison.Ordinal));   // the verdict on the topic stays
    }

    [Theory]
    [InlineData(true, 4, "could not run")]
    [InlineData(false, 1, "would not post this")]
    public async Task Without_the_editors_yes_a_pack_is_not_ready(bool broken, int worth, string reason)
    {
        var (app, gemini, _) = WithGemini();
        using var __ = app;
        (gemini.EditorBroken, gemini.Worth) = (broken, worth);
        var pack = await PackAsync(app, await OwnerAsync(app));
        Assert.False(pack.Signal.Ready);
        Assert.Contains(pack.Signal.Reasons, r => r.Contains(reason, StringComparison.Ordinal));

        // One tap on the phone doesn't publish it either.
        using var scope = app.Services.CreateScope();
        var packs = scope.ServiceProvider.GetRequiredService<ContentPackService>();
        var tap = await packs.ApproveAsync((await packs.FindAsync(pack.Id, CancellationToken.None))!, "telegram:1", "telegram", null, CancellationToken.None);
        Assert.False(tap.Ok);
        Assert.Contains("advises against", tap.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_strong_model_falls_back_and_the_pack_says_who_wrote_it()
    {
        var (app, gemini, _) = WithGemini();
        using var __ = app;
        gemini.MissingModel = "gemini-4-hydrogen";
        var pack = await PackAsync(app, await OwnerAsync(app));
        Assert.True(pack.Signal.Ready, string.Join(" ", pack.Signal.Reasons));
        Assert.Contains("gemini-3.5-flash-lite", gemini.Models);
    }

    [Fact]
    public async Task A_pack_that_a_restart_left_half_written_is_written_again()
    {
        var (app, _, _) = WithGemini();
        using var __ = app;
        var owner = await OwnerAsync(app);
        var pack = await PackAsync(app, owner);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        async Task Leave(int minutes) => await db.ContentPacks.Where(p => p.Id == pack.Id).ExecuteUpdateAsync(x => x
            .SetProperty(p => p.Status, PackStatus.Writing).SetProperty(p => p.UpdatedAt, DateTime.UtcNow.AddMinutes(-minutes)));
        var stuck = app.Services.GetRequiredService<SignalDesk.Api.Content.StuckPacks>();
        await Leave(5);
        Assert.Equal(0, await stuck.ReviveAsync(CancellationToken.None));   // still at work
        await Leave(25);
        Assert.Equal(1, await stuck.ReviveAsync(CancellationToken.None));
        for (var i = 0; i < 100; i++)
        {
            var now = (await owner.GetFromJsonAsync<PackLite>($"/api/workspaces/{Ws}/packs/{pack.Id}"))!;
            if (now.Status == "AwaitingApproval") return;
            await Task.Delay(100);
        }
        Assert.Fail("The pack was not written again.");
    }

    [Fact]
    public async Task A_higher_limit_leaves_the_day_without_cards_and_keeps_what_came_close()
    {
        var (app, _, _) = WithGemini();
        using var __ = app;
        var owner = await OwnerAsync(app);
        var url = $"/api/workspaces/{Ws}/topic-settings";
        var before = (await owner.GetFromJsonAsync<SettingsLite>(url))!;
        Assert.Equal((80, 50), (before.MinTrust, before.MinInterest));
        object Input(int trust) => new { weightRecency = 20, weightSources = 25, weightDepth = 20, weightFit = 20, weightNovelty = 15, cardsPerBuild = 6, sendToTelegram = false, focusKeywords = before.FocusKeywords, minTrust = trust, minInterest = 50 };
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(url, Input(20))).StatusCode);
        (await owner.PutAsJsonAsync(url, Input(98))).EnsureSuccessStatusCode();
        try
        {
            var topics = await ShiftAsync(owner);
            Assert.DoesNotContain(topics, t => t.Status == "Card");
            Assert.Contains(topics, t => t.Status == "NeedsLook" && t.Trust >= 80);
        }
        finally { (await owner.PutAsJsonAsync(url, Input(80))).EnsureSuccessStatusCode(); }
    }

    private static async Task<PackLite> PackAsync(WebApplicationFactory<Program> app, HttpClient owner)
    {
        var card = (await ShiftAsync(owner)).First(t => t.Status == "Card");
        (await owner.PostAsync($"/api/workspaces/{Ws}/topics/{card.Id}/pick", null)).EnsureSuccessStatusCode();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            var result = await scope.ServiceProvider.GetRequiredService<ContentPackService>().BuildAsync(await db.Topics.SingleAsync(t => t.Id == card.Id), "test", null, CancellationToken.None);
            Assert.True(result.Ok, result.Message);
            return (await owner.GetFromJsonAsync<PackLite>($"/api/workspaces/{Ws}/packs/{result.Pack!.Id}"))!;
        }
    }

    [Fact]
    public async Task Echo_removes_a_benefit_nobody_stated_and_the_pack_is_ready()
    {
        var (app, gemini, _) = WithGemini();
        using var __ = app;
        var pack = await PackAsync(app, await OwnerAsync(app));

        var post = pack.Drafts.Single(d => d.Channel == "linkedin");
        Assert.DoesNotContain("faster testing", post.Body);
        Assert.Contains("https://openai.com/index/gpt-9-nova", post.Body);
        Assert.Equal(2, post.Version);
        Assert.Equal(1, gemini.FixCalls);
        Assert.Contains(pack.Notes, n => n.Contains("corrected 1 line itself", StringComparison.Ordinal));
        Assert.True(pack.Signal.Ready, string.Join("; ", pack.Signal.Reasons));
        Assert.Equal("AwaitingApproval", pack.Status);

        // The writer saw proven facts only; the checker compared with the full page and knows whose figure "24 hours" is.
        var writer = gemini.Prompts.First(p => p.StartsWith("You write social media posts", StringComparison.Ordinal));
        Assert.Contains("FACT: ", writer);
        Assert.Contains("STYLE RULE", writer);
        Assert.Contains("Conditions to respect: Access starts with paid plans", writer);
        Assert.DoesNotContain("40%", writer);
        var checker = gemini.Prompts.First(p => p.StartsWith("You are a strict fact-checker", StringComparison.Ordinal));
        Assert.Contains("without a restart", checker);
        Assert.Contains("OWN FIGURES", checker);
    }

    [Fact]
    public async Task What_Echo_cannot_fix_in_two_rounds_is_shown_to_the_owner()
    {
        var (app, gemini, _) = WithGemini();
        using var __ = app;
        gemini.StubbornWriter = true;
        var pack = await PackAsync(app, await OwnerAsync(app));
        Assert.Equal(ContentPackService.FixRounds, gemini.FixCalls);
        Assert.Equal("NeedsFixes", pack.Status);
        Assert.False(pack.Signal.Ready);
        Assert.Contains(pack.Signal.Reasons, r => r.StartsWith("LinkedIn:", StringComparison.Ordinal) && r.Contains("faster testing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_morning_check_reports_an_instagram_account_that_stopped_answering()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        (await owner.PostAsync($"/api/workspaces/{DemoSeeder.NarasimhaSn}/channels/instagram/connect", null)).EnsureSuccessStatusCode();
        using var scope = factory.Services.CreateScope();
        var health = scope.ServiceProvider.GetRequiredService<ChannelHealth>();
        Assert.DoesNotContain(await health.CheckAsync(CancellationToken.None), p => p.StartsWith("Instagram", StringComparison.Ordinal));
        factory.Instagram.AccountGone = true;
        try { Assert.Contains(await health.CheckAsync(CancellationToken.None), p => p.StartsWith("Instagram", StringComparison.Ordinal) && p.Contains("100/33", StringComparison.Ordinal)); }
        finally { factory.Instagram.AccountGone = false; }
    }
}
