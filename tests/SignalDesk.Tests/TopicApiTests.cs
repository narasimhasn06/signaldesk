using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

/// <summary>Day 4: topics built after a shift, decisions from the web, and the owner-only Telegram webhook.</summary>
[Collection(ApiCollection.Name)]
public class TopicApiTests(ApiFactory factory)
{
    public sealed record PartBody(string Factor, double Points, int Max, string Reason);
    public sealed record TopicBody(Guid Id, Guid ShiftId, int Rank, string Status, string Title, string WhatHappened, string WhyItMatters,
        string Angle, int Score, List<PartBody> Breakdown, List<string> Links, List<string> SourceNames, int ItemCount, DateTime NewestAt,
        DateTime BuiltAt, DateTime? SentAt, DateTime? DecidedAt, string? DecidedVia, string? DecidedByName, Guid? CombinedIntoId);
    public sealed record TopicsBody(string? Date, List<string> Dates, List<TopicBody> Topics, bool CanDecide, bool CanBuild, bool TelegramReady);
    public sealed record SettingsBody(int WeightRecency, int WeightSources, int WeightDepth, int WeightFit, int WeightNovelty,
        int CardsPerBuild, bool SendToTelegram, List<string> FocusKeywords, bool CanEdit);

    private const string Ws = DemoSeeder.Dhruvika;

    private async Task<List<TopicBody>> FreshCardsAsync(HttpClient owner)
    {
        (await owner.PostAsync($"/api/workspaces/{Ws}/shifts", null)).EnsureSuccessStatusCode();
        var topics = (await owner.GetFromJsonAsync<TopicsBody>($"/api/workspaces/{Ws}/topics"))!;
        return topics.Topics.Where(t => t.Status == "Card").OrderBy(t => t.Rank).ToList();
    }

    private static HttpRequestMessage Hook(string json, string? secret = ApiFactory.TelegramSecret)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/channels/hooks/telegram") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (secret is not null) req.Headers.Add("X-Telegram-Bot-Api-Secret-Token", secret);
        return req;
    }

    private static string Callback(string fromId, string data) =>
        $$$"""{"update_id":1,"callback_query":{"id":"cb1","from":{"id":{{{fromId}}},"username":"someone"},"message":{"message_id":5,"chat":{"id":{{{fromId}}}}},"data":"{{{data}}}"}}""";

    [Fact]
    public async Task A_shift_builds_up_to_six_cards_with_score_reasons_and_links()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var cards = await FreshCardsAsync(owner);

        Assert.InRange(cards.Count, 1, 6);
        Assert.All(cards, c =>
        {
            Assert.Equal(5, c.Breakdown.Count);
            Assert.All(c.Breakdown, p => Assert.False(string.IsNullOrWhiteSpace(p.Reason)));
            Assert.InRange(c.Score, 0, 100);
            Assert.NotEmpty(c.Links);
            Assert.InRange(c.Links.Count, 1, 3);
        });
        // The GPT-9 Nova story (OpenAI, TechCrunch, Hacker News) is one topic with at least two links.
        var nova = Assert.Single(cards, c => c.Title.Contains("GPT-9 Nova", StringComparison.Ordinal));
        Assert.True(nova.Links.Count >= 2);
        Assert.Contains("OpenAI News", nova.SourceNames);
        // Cards are ordered best first.
        Assert.Equal(cards.Select(c => c.Score).OrderDescending(), cards.Select(c => c.Score));

        var all = (await owner.GetFromJsonAsync<TopicsBody>($"/api/workspaces/{Ws}/topics?all=true"))!;
        Assert.True(all.Topics.Count >= cards.Count);
        Assert.True(all.CanDecide);
    }

    [Fact]
    public async Task Pick_and_skip_from_the_web_change_the_status_and_viewers_cannot()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var cards = await FreshCardsAsync(owner);
        Assert.True(cards.Count >= 2);

        var picked = (await (await owner.PostAsync($"/api/workspaces/{Ws}/topics/{cards[0].Id}/pick", null)).Content.ReadFromJsonAsync<TopicBody>())!;
        Assert.Equal("Picked", picked.Status);
        Assert.Equal("web", picked.DecidedVia);
        Assert.Equal("Narasimha Murthy SN", picked.DecidedByName);

        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        var skipped = await editor.PostAsync($"/api/workspaces/{Ws}/topics/{cards[1].Id}/skip", null);
        skipped.EnsureSuccessStatusCode();

        var demo = await factory.SignedInClientAsync(DemoSeeder.DemoEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.PostAsync($"/api/workspaces/{Ws}/topics/{cards[0].Id}/skip", null)).StatusCode);
        Assert.False((await demo.GetFromJsonAsync<TopicsBody>($"/api/workspaces/{Ws}/topics"))!.CanDecide);
    }

    [Fact]
    public async Task Combine_merges_one_card_into_another()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var cards = await FreshCardsAsync(owner);
        Assert.True(cards.Count >= 2);
        var res = await owner.PostAsJsonAsync($"/api/workspaces/{Ws}/topics/{cards[1].Id}/combine", new { intoId = cards[0].Id });
        res.EnsureSuccessStatusCode();
        var into = (await res.Content.ReadFromJsonAsync<TopicBody>())!;
        Assert.Equal(cards[0].ItemCount + cards[1].ItemCount, into.ItemCount);

        var all = (await owner.GetFromJsonAsync<TopicsBody>($"/api/workspaces/{Ws}/topics"))!;
        var merged = Assert.Single(all.Topics, t => t.Id == cards[1].Id);
        Assert.Equal("Combined", merged.Status);
        Assert.Equal(cards[0].Id, merged.CombinedIntoId);
    }

    [Fact]
    public async Task Telegram_webhook_needs_the_secret_and_only_the_owner_can_act()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var cards = await FreshCardsAsync(owner);
        var card = cards[^1];
        var data = $"tp:{card.Id:N}";
        var anonymous = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(Hook(Callback(ApiFactory.TelegramOwner, data), secret: null))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(Hook(Callback(ApiFactory.TelegramOwner, data), secret: "wrong"))).StatusCode);

        // Another chat: refused, logged, nothing changes.
        var stranger = await anonymous.SendAsync(Hook(Callback("999999", data)));
        stranger.EnsureSuccessStatusCode();
        Assert.Contains("Rejected", await stranger.Content.ReadAsStringAsync());
        Assert.Equal("Card", (await TopicAsync(owner, card.Id)).Status);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            Assert.True(await db.ActivityLog.AnyAsync(a => a.Action == ActivityActions.TelegramRejected && a.Actor == "telegram:999999"));
        }

        // The owner's chat: picked, and the web page shows it at once.
        var mine = await anonymous.SendAsync(Hook(Callback(ApiFactory.TelegramOwner, data)));
        mine.EnsureSuccessStatusCode();
        Assert.Contains("Handled", await mine.Content.ReadAsStringAsync());
        var after = await TopicAsync(owner, card.Id);
        Assert.Equal("Picked", after.Status);
        Assert.Equal("telegram", after.DecidedVia);
        Assert.Equal("Owner (Telegram)", after.DecidedByName);

        // A message from a stranger is refused and logged too.
        var text = """{"update_id":2,"message":{"message_id":9,"from":{"id":777},"chat":{"id":777},"text":"/start"}}""";
        Assert.Contains("Rejected", await (await anonymous.SendAsync(Hook(text))).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Topic_settings_weights_must_add_up_to_100_and_only_the_owner_edits()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var url = $"/api/workspaces/{Ws}/topic-settings";
        var s = (await owner.GetFromJsonAsync<SettingsBody>(url))!;
        Assert.Equal(100, s.WeightRecency + s.WeightSources + s.WeightDepth + s.WeightFit + s.WeightNovelty);
        Assert.False(s.SendToTelegram);              // only the real workspace sends cards by default
        Assert.Contains("small business", s.FocusKeywords);

        var bad = await owner.PutAsJsonAsync(url, new { weightRecency = 50, weightSources = 50, weightDepth = 10, weightFit = 0, weightNovelty = 0, cardsPerBuild = 6, sendToTelegram = false, focusKeywords = new[] { "x" } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var good = await owner.PutAsJsonAsync(url, new { weightRecency = 30, weightSources = 30, weightDepth = 20, weightFit = 10, weightNovelty = 10, cardsPerBuild = 5, sendToTelegram = false, focusKeywords = s.FocusKeywords });
        good.EnsureSuccessStatusCode();
        Assert.Equal(5, (await good.Content.ReadFromJsonAsync<SettingsBody>())!.CardsPerBuild);

        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsJsonAsync(url, new { weightRecency = 20, weightSources = 25, weightDepth = 20, weightFit = 20, weightNovelty = 15, cardsPerBuild = 6, sendToTelegram = false })).StatusCode);

        // Put the defaults back for the other tests.
        (await owner.PutAsJsonAsync(url, new { weightRecency = 20, weightSources = 25, weightDepth = 20, weightFit = 20, weightNovelty = 15, cardsPerBuild = 6, sendToTelegram = false, focusKeywords = s.FocusKeywords })).EnsureSuccessStatusCode();
    }

    private async Task<TopicBody> TopicAsync(HttpClient client, Guid id)
    {
        var all = (await client.GetFromJsonAsync<TopicsBody>($"/api/workspaces/{Ws}/topics?all=true"))!;
        return Assert.Single(all.Topics, t => t.Id == id);
    }
}
