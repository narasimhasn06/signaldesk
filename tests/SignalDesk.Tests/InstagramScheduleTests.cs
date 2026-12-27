using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

/// <summary>Day 10: connect Instagram, publish an approved Short as a Reel (queued, then the scheduler), schedules and the calendar.</summary>
[Collection(ApiCollection.Name)]
public class InstagramScheduleTests(ApiFactory factory)
{
    private sealed record ChannelLite(string Channel, bool Connected, string? AccountName, bool CanConnect, string? Reason);
    private sealed record ChannelsLite(List<ChannelLite> Channels);
    private sealed record InstagramLite(string State, string Reason, bool Connected, string? Account, bool CanPublish, string? MediaId, string? Url,
        string? LastError, bool CoverSet, DateTime? ScheduledFor);
    private sealed record ScheduleLite(Guid Id, string Channel, DateTime At, string Status, string? Privacy, bool ShareToFeed, string? Warning, bool CanCancel);
    private sealed record PackLite(Guid Id, string Status, string? StatusReason, InstagramLite Instagram, List<ScheduleLite> Schedules);
    private sealed record ActionLite(string Message, PackLite Pack);
    private sealed record TopicLite(Guid Id, string Status);
    private sealed record TopicsLite(List<TopicLite> Topics);
    private sealed record SummaryLite(Guid Id, string Status);
    private sealed record PackListLite(List<SummaryLite> Packs);
    private sealed record ItemLite(Guid? ScheduleId, Guid? PackId, string Channel, DateTime At, string Status, string? Url, string? Note, string? Warning, bool CanCancel);
    private sealed record CalendarLite(DateTime From, DateTime To, List<ItemLite> Items, bool CanSchedule);

    private const string Ws = DemoSeeder.NarasimhaSn;

    private async Task ConnectInstagramAsync(HttpClient owner)
    {
        var res = await owner.PostAsync($"/api/workspaces/{Ws}/channels/instagram/connect", null);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
    }

    private async Task RunSchedulerAsync()
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ScheduleService>().RunDueAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Instagram_connects_with_the_system_user_token_stored_encrypted()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/channels/instagram/connect", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/workspaces/{DemoSeeder.KoduLabs}/channels/instagram/connect", null)).StatusCode);
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/channels/instagram/connect", null)).StatusCode);

        await ConnectInstagramAsync(owner);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            var conn = await db.ChannelConnections.AsNoTracking().SingleAsync(c => c.Channel == "instagram" && db.Workspaces.Any(w => w.Id == c.WorkspaceId && w.Slug == Ws));
            Assert.Equal((FakeInstagram.UserId, "@" + FakeInstagram.Username), (conn.AccountId, conn.AccountName));
            Assert.DoesNotContain(FakeInstagram.Token, conn.ProtectedToken);
            Assert.Equal(FakeInstagram.Token, scope.ServiceProvider.GetRequiredService<TokenProtector>().Unprotect(conn.ProtectedToken));
        }
        factory.Instagram.QuotaUsed = 3;
        var limit = await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{Ws}/channels/instagram/limit");
        factory.Instagram.QuotaUsed = 0;
        Assert.Equal((3, 100, 97), (limit.GetProperty("used").GetInt32(), limit.GetProperty("total").GetInt32(), limit.GetProperty("remaining").GetInt32()));
        var raw = await owner.GetStringAsync($"/api/workspaces/{Ws}/channels");
        Assert.DoesNotContain(FakeInstagram.Token, raw);
        var ig = JsonSerializer.Deserialize<ChannelsLite>(raw, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Channels.Single(c => c.Channel == "instagram");
        Assert.True(ig.Connected);
        Assert.Equal("@" + FakeInstagram.Username, ig.AccountName);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/workspaces/{Ws}/channels/instagram")).StatusCode);
        Assert.False((await owner.GetFromJsonAsync<ChannelsLite>($"/api/workspaces/{Ws}/channels"))!.Channels.Single(c => c.Channel == "instagram").Connected);
        await ConnectInstagramAsync(owner);
    }

    [Fact]
    public async Task An_approved_Short_publishes_once_as_a_Reel_with_its_cover_and_the_AI_label()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        await ConnectInstagramAsync(owner);
        factory.Instagram.QuotaUsed = 0;
        var pack = await ApprovedShortAsync(owner);

        var ready = (await owner.GetFromJsonAsync<PackLite>(Url(pack)))!;
        Assert.Equal("Ready", ready.Instagram.State);
        Assert.True(ready.Instagram.CanPublish);
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsJsonAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/packs/{pack}/instagram", new { })).StatusCode);

        var before = factory.Instagram.Containers.Count();
        var res = await owner.PostAsJsonAsync(Url(pack, "/instagram"), new { shareToFeed = true });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        var queued = (await res.Content.ReadFromJsonAsync<ActionLite>())!;
        Assert.StartsWith("Queued", queued.Message);
        Assert.Equal("Queued", queued.Pack.Instagram.State);
        Assert.Single(queued.Pack.Schedules, s => s.Channel == "instagram");
        // A second press while queued does not queue it twice.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Url(pack, "/instagram"), new { })).StatusCode);

        await RunSchedulerAsync();
        var done = (await owner.GetFromJsonAsync<PackLite>(Url(pack)))!;
        Assert.Equal("Published", done.Instagram.State);
        Assert.Equal((FakeInstagram.MediaId, FakeInstagram.Permalink), (done.Instagram.MediaId, done.Instagram.Url));
        Assert.True(done.Instagram.CoverSet);
        Assert.Empty(done.Schedules);

        var container = Assert.Single(factory.Instagram.Containers.Skip(before));
        Assert.Equal(("REELS", "true", "true"), (container.Form["media_type"], container.Form["is_ai_generated"], container.Form["share_to_feed"]));
        Assert.StartsWith("https://media.test/final/", container.Form["video_url"]);
        Assert.EndsWith("/thumbnail.jpg", container.Form["cover_url"]);
        Assert.False(string.IsNullOrWhiteSpace(container.Form["caption"]));
        Assert.Equal(FakeInstagram.Token, container.Authorization);

        // Published once: the button and the scheduler both refuse a second Reel.
        var publishes = factory.Instagram.Publishes.Count();
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Url(pack, "/instagram"), new { })).StatusCode);
        await RunSchedulerAsync();
        Assert.Equal(publishes, factory.Instagram.Publishes.Count());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        var pub = await db.Publications.AsNoTracking().SingleAsync(p => p.PackId == pack && p.Channel == ContentChannel.Instagram);
        Assert.True(pub.Succeeded);
        var row = await db.ScheduledPosts.AsNoTracking().SingleAsync(s => s.PackId == pack && s.Channel == ContentChannel.Instagram);
        Assert.Equal((ScheduleStatus.Done, pub.Id), (row.Status, row.PublicationId));
        Assert.True(await db.ActivityLog.AnyAsync(a => a.Action == ActivityActions.PackInstagramPublished && a.WorkspaceId == pub.WorkspaceId));
    }

    [Fact]
    public async Task A_Reel_Meta_cannot_process_or_over_the_daily_limit_fails_and_can_be_retried()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        await ConnectInstagramAsync(owner);
        var pack = await ApprovedShortAsync(owner, caption: "A caption Meta will refuse FAILME #ai");

        (await owner.PostAsJsonAsync(Url(pack, "/instagram"), new { })).EnsureSuccessStatusCode();
        await RunSchedulerAsync();
        var failed = (await owner.GetFromJsonAsync<PackLite>(Url(pack)))!;
        Assert.Equal("Failed", failed.Instagram.State);
        Assert.Contains("ERROR", failed.Instagram.LastError);
        Assert.Contains("2207026", failed.Instagram.LastError);
        Assert.True(failed.Instagram.CanPublish);

        // The limit: nothing is created when 100 posts went out in the last 24 hours.
        factory.Instagram.QuotaUsed = 100;
        var containers = factory.Instagram.Containers.Count();
        (await owner.PostAsJsonAsync(Url(pack, "/instagram"), new { })).EnsureSuccessStatusCode();
        await RunSchedulerAsync();
        factory.Instagram.QuotaUsed = 0;
        Assert.Equal(containers, factory.Instagram.Containers.Count());
        var limited = (await owner.GetFromJsonAsync<PackLite>(Url(pack)))!;
        Assert.Contains("limit of 100", limited.Instagram.LastError);
    }

    [Fact]
    public async Task Fictional_and_unapproved_Shorts_never_reach_Instagram()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var fictional = await PackAsync(owner, DemoSeeder.Dhruvika);
        var p = (await owner.GetFromJsonAsync<PackLite>($"/api/workspaces/{DemoSeeder.Dhruvika}/packs/{fictional}"))!;
        Assert.Equal("NotAllowed", p.Instagram.State);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/packs/{fictional}/instagram", new { })).StatusCode);

        await ConnectInstagramAsync(owner);
        var unapproved = await PackAsync(owner, Ws);
        var u = (await owner.GetFromJsonAsync<PackLite>(Url(unapproved)))!;
        Assert.Equal("NotReady", u.Instagram.State);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Url(unapproved, "/instagram"), new { })).StatusCode);
    }

    [Fact]
    public async Task A_scheduled_Reel_waits_for_its_time_shows_on_the_calendar_and_stops_if_the_Short_is_edited()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        await ConnectInstagramAsync(owner);
        var pack = await ApprovedShortAsync(owner);
        var at = DateTime.UtcNow.AddDays(1).AddMinutes(7);

        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Url(pack, "/schedule"), new { channel = "instagram", at = DateTime.UtcNow.AddHours(-1) })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Url(pack, "/schedule"), new { channel = "instagram", at = DateTime.UtcNow.AddDays(90) })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Url(pack, "/schedule"), new { channel = "tiktok", at })).StatusCode);
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsJsonAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/packs/{pack}/schedule", new { channel = "instagram", at })).StatusCode);

        var res = await owner.PostAsJsonAsync(Url(pack, "/schedule"), new { channel = "instagram", at, shareToFeed = false });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        var scheduled = (await res.Content.ReadFromJsonAsync<ActionLite>())!.Pack;
        Assert.Equal("Scheduled", scheduled.Instagram.State);
        var s = Assert.Single(scheduled.Schedules);
        Assert.Equal(("instagram", false, true), (s.Channel, s.ShareToFeed, s.CanCancel));

        // Not due yet: the scheduler leaves it.
        var containers = factory.Instagram.Containers.Count();
        await RunSchedulerAsync();
        Assert.Equal(containers, factory.Instagram.Containers.Count());

        // The calendar week holds it; scheduling again moves it rather than adding a second one.
        var cal = (await owner.GetFromJsonAsync<CalendarLite>($"/api/workspaces/{Ws}/calendar?week={at:yyyy-MM-dd}&offset=330"))!;
        var item = Assert.Single(cal.Items, i => i.ScheduleId == s.Id);
        Assert.Equal(("Scheduled", true), (item.Status, item.CanCancel));
        var later = at.AddHours(2);
        var moved = (await (await owner.PostAsJsonAsync(Url(pack, "/schedule"), new { channel = "instagram", at = later })).Content.ReadFromJsonAsync<ActionLite>())!.Pack;
        Assert.Equal(s.Id, Assert.Single(moved.Schedules).Id);

        // An edit to the Instagram caption withdraws the Short's approval: the calendar warns, and at its time nothing goes out.
        var edit = await owner.PutAsJsonAsync(Url(pack, "/drafts/instagram"), new { body = "A new caption for the Reel. #ai #news" });
        Assert.True(edit.IsSuccessStatusCode, await edit.Content.ReadAsStringAsync());
        cal = (await owner.GetFromJsonAsync<CalendarLite>($"/api/workspaces/{Ws}/calendar?from={at.AddDays(-1):O}&to={at.AddDays(1):O}"))!;
        Assert.NotNull(Assert.Single(cal.Items, i => i.ScheduleId == s.Id).Warning);
        await MakeDueAsync(s.Id);
        await RunSchedulerAsync();
        Assert.Equal(containers, factory.Instagram.Containers.Count());
        using var scope = factory.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>().ScheduledPosts.AsNoTracking().SingleAsync(x => x.Id == s.Id);
        Assert.Equal(ScheduleStatus.Failed, row.Status);
        Assert.Contains("approve", row.Note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_scheduled_LinkedIn_post_is_approved_for_its_time_and_cancelling_takes_the_approval_back()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        // Drafts-only and fictional workspaces can't schedule LinkedIn (they never publish).
        var fictional = await PackAsync(owner, DemoSeeder.Dhruvika);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/packs/{fictional}/schedule",
            new { channel = "linkedin", at = DateTime.UtcNow.AddHours(3) })).StatusCode);

        await ConnectLinkedInAsync(owner);
        var pack = await PackAsync(owner, Ws);
        var res = await owner.PostAsJsonAsync(Url(pack, "/schedule"), new { channel = "linkedin", at = DateTime.UtcNow.AddHours(3) });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        var p = (await res.Content.ReadFromJsonAsync<ActionLite>())!.Pack;
        Assert.Equal("ReadyToPublish", p.Status);
        Assert.StartsWith(ContentPackService.ScheduledPrefix, p.StatusReason);
        var s = Assert.Single(p.Schedules);

        // Cancel: nothing is posted and the pack waits for approval again.
        var cancel = await owner.DeleteAsync(Url(pack, $"/schedule/{s.Id}"));
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());
        var back = (await cancel.Content.ReadFromJsonAsync<ActionLite>())!.Pack;
        Assert.Equal("AwaitingApproval", back.Status);
        Assert.Empty(back.Schedules);

        // Scheduled again, and its time comes: posted once by the scheduler.
        var again = (await (await owner.PostAsJsonAsync(Url(pack, "/schedule"), new { channel = "linkedin", at = DateTime.UtcNow.AddHours(1) }))
            .Content.ReadFromJsonAsync<ActionLite>())!.Pack;
        var posts = factory.LinkedIn.Posts.Count();
        await MakeDueAsync(Assert.Single(again.Schedules).Id);
        await RunSchedulerAsync();
        Assert.Equal(posts + 1, factory.LinkedIn.Posts.Count());
        Assert.Equal("Published", (await owner.GetFromJsonAsync<PackLite>(Url(pack)))!.Status);
        var cal = (await owner.GetFromJsonAsync<CalendarLite>($"/api/workspaces/{Ws}/calendar"))!;
        var done = Assert.Single(cal.Items, i => i.PackId == pack && i.Channel == "linkedin" && i.Status == "Done");
        Assert.Contains(cal.Items, i => i.PackId == pack && i.Channel == "linkedin" && i.Status == "Cancelled");
        Assert.NotNull(done.Url);
    }

    [Fact]
    public async Task An_edited_LinkedIn_post_is_not_posted_at_its_scheduled_time()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        await ConnectLinkedInAsync(owner);
        var pack = await PackAsync(owner, Ws);
        var p = (await (await owner.PostAsJsonAsync(Url(pack, "/schedule"), new { channel = "linkedin", at = DateTime.UtcNow.AddHours(2) }))
            .Content.ReadFromJsonAsync<ActionLite>())!.Pack;
        var id = Assert.Single(p.Schedules).Id;
        var edit = await owner.PutAsJsonAsync(Url(pack, "/drafts/linkedin"), new { body = $"An edited post, take {Letters()}.\n\nStill about the news, in plain words." });
        Assert.True(edit.IsSuccessStatusCode, await edit.Content.ReadAsStringAsync());
        Assert.NotNull((await owner.GetFromJsonAsync<PackLite>(Url(pack)))!.Schedules.Single().Warning);

        var posts = factory.LinkedIn.Posts.Count();
        await MakeDueAsync(id);
        await RunSchedulerAsync();
        Assert.Equal(posts, factory.LinkedIn.Posts.Count());
        using var scope = factory.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>().ScheduledPosts.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(ScheduleStatus.Cancelled, row.Status);
    }

    [Fact]
    public void Instagram_and_schedule_rules()
    {
        Assert.Equal(2, InstagramRules.Hashtags("Two tags #ai and #news, not a#b or &#39;"));
        Assert.Equal(1, InstagramRules.Mentions("Hi @narasimha.automation, mail me at a@b.com"));
        var longCaption = string.Join(' ', Enumerable.Repeat("word", 600));
        var cut = InstagramRules.Caption(longCaption);
        Assert.True(cut.Length <= InstagramRules.CaptionLimit);
        Assert.EndsWith("…", cut);
        Assert.Equal("short", InstagramRules.Caption("  short \r\n"));
        Assert.Contains(InstagramRules.Problems("ok", 30, "http://insecure.test/a.mp4"), p => p.Contains("https"));
        Assert.Contains(InstagramRules.Problems("ok", 2, "https://media.test/a.mp4"), p => p.Contains("3 seconds"));
        Assert.Contains(InstagramRules.Problems(string.Join(' ', Enumerable.Range(0, 31).Select(i => $"#t{i}")), 30, "https://media.test/a.mp4"),
            p => p.Contains("31 hashtags"));
        Assert.Empty(InstagramRules.Problems("Fine caption #ai", 45, "https://media.test/a.mp4"));
        Assert.Equal(0, InstagramRules.Remaining(100, 100));

        var now = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
        Assert.Null(ScheduleRules.Problem(now.AddMinutes(-1), now));
        Assert.NotNull(ScheduleRules.Problem(now.AddMinutes(-10), now));
        Assert.NotNull(ScheduleRules.Problem(now.AddDays(61), now));
        // Thursday 24 Dec 2026, 01:00 in India (UTC+5:30) is still Wednesday 19:30 UTC: the week starts Monday 21 Dec, 00:00 IST.
        var (from, to) = ScheduleRules.Week(new DateTime(2026, 12, 23, 19, 30, 0, DateTimeKind.Utc), 330);
        Assert.Equal(new DateTime(2026, 12, 20, 18, 30, 0, DateTimeKind.Utc), from);
        Assert.Equal(from.AddDays(7), to);
    }

    private async Task MakeDueAsync(Guid scheduleId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        await db.ScheduledPosts.Where(s => s.Id == scheduleId).ExecuteUpdateAsync(u => u.SetProperty(s => s.DueAt, DateTime.UtcNow.AddMinutes(-1)));
    }

    private async Task ConnectLinkedInAsync(HttpClient owner)
    {
        var start = await owner.PostAsync($"/api/workspaces/{Ws}/channels/linkedin/connect", null);
        start.EnsureSuccessStatusCode();
        var url = new Uri((await start.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["url"]);
        var state = System.Web.HttpUtility.ParseQueryString(url.Query)["state"]!;
        var noRedirect = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var back = await noRedirect.GetAsync($"/api/channels/linkedin/callback?code={FakeLinkedIn.Code}&state={Uri.EscapeDataString(state)}");
        Assert.Contains("linkedin=connected", back.Headers.Location!.ToString());
    }

    /// <summary>A unique word without digits (digits would be checked as claims).</summary>
    private static string Letters() => new(Guid.NewGuid().ToString("N").Select(c => (char)('a' + c % 16)).ToArray());

    private static string Url(Guid pack, string rest = "") => $"/api/workspaces/{Ws}/packs/{pack}{rest}";

    private static async Task<Guid> PackAsync(HttpClient owner, string ws)
    {
        (await owner.PostAsync($"/api/workspaces/{ws}/shifts", null)).EnsureSuccessStatusCode();
        var topics = (await owner.GetFromJsonAsync<TopicsLite>($"/api/workspaces/{ws}/topics"))!;
        var card = topics.Topics.FirstOrDefault(t => t.Status == "Card");
        if (card is null)
            return (await owner.GetFromJsonAsync<PackListLite>($"/api/workspaces/{ws}/packs"))!.Packs.First(p => p.Status is "AwaitingApproval").Id;
        (await owner.PostAsync($"/api/workspaces/{ws}/topics/{card.Id}/pick", null)).EnsureSuccessStatusCode();
        var res = await owner.PostAsync($"/api/workspaces/{ws}/topics/{card.Id}/pack", null);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<ActionLite>())!.Pack.Id;
    }

    /// <summary>A Narasimha SN pack with a fresh script (and caption), rendered and composed (fakes), and its Short approved.</summary>
    private async Task<Guid> ApprovedShortAsync(HttpClient owner, string? caption = null)
    {
        var pack = await PackAsync(owner, Ws);
        var edit = await owner.PutAsJsonAsync(Url(pack, "/drafts/script"),
            new { body = $"A short hook, take {Letters()}.\n\nOne beat about the news, in plain words.\n\nFollow for more." });
        Assert.True(edit.IsSuccessStatusCode, await edit.Content.ReadAsStringAsync());
        if (caption is not null)
        {
            var c = await owner.PutAsJsonAsync(Url(pack, "/drafts/instagram"), new { body = caption });
            Assert.True(c.IsSuccessStatusCode, await c.Content.ReadAsStringAsync());
        }
        (await owner.PostAsync(Url(pack, "/render"), null)).EnsureSuccessStatusCode();
        using (var scope = factory.Services.CreateScope())
        {
            var renders = scope.ServiceProvider.GetRequiredService<RenderService>();
            while (await renders.ProcessNextAsync(CancellationToken.None) is not null) { }
            var composer = scope.ServiceProvider.GetRequiredService<ComposeService>();
            while (await composer.ProcessNextAsync(CancellationToken.None) is not null) { }
        }
        var approve = await owner.PostAsync(Url(pack, "/approve?channel=video"), null);
        Assert.True(approve.IsSuccessStatusCode, await approve.Content.ReadAsStringAsync());
        return pack;
    }
}
