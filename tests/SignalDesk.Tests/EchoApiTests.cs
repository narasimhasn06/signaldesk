using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Echo;
using SignalDesk.Infrastructure.Email;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Seed;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Tests;

/// <summary>Day 11 against the database: pause and resume, reports sent once, the timesheet, L3 and who may change what. Uses its own workspace.</summary>
[Collection(ApiCollection.Name)]
public class EchoApiTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Slug = "echo-test";
    private Guid _ws;

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Telegram and Brevo in one: keeps every body, and can refuse.</summary>
    private sealed class Inbox : HttpMessageHandler
    {
        public List<(string Url, string Body, string? Key)> Sent { get; } = [];
        public bool Refuse { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add((request.RequestUri!.ToString(), await request.Content!.ReadAsStringAsync(ct), request.Headers.TryGetValues("api-key", out var k) ? k.First() : null));
            return new HttpResponseMessage(Refuse ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
            { Content = new StringContent(Refuse ? """{"ok":false,"description":"no","message":"unknown sender"}""" : """{"ok":true,"result":{"message_id":7},"messageId":"<1@x>"}""", Encoding.UTF8, "application/json") };
        }
        protected override void Dispose(bool disposing) { }
    }

    private (WebApplicationFactory<Program> App, Inbox Inbox, Clock Clock) App(DateTimeOffset? now = null)
    {
        var inbox = new Inbox();
        var clock = new Clock(now ?? DateTimeOffset.UtcNow);
        var app = factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Telegram:BotToken"] = "1:test", ["Telegram:UpdatesMode"] = "off", ["Brevo:ApiKey"] = "brevo-test", ["Brevo:From"] = "Echo <hello@example.com>",
                ["Content:WebBaseUrl"] = "https://desk.test",
            }));
            b.ConfigureTestServices(s =>
            {
                s.AddHttpClient(TelegramClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => inbox);
                s.AddHttpClient(BrevoEmailSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => inbox);
                if (now is not null) s.AddSingleton<TimeProvider>(clock);
            });
        });
        return (app, inbox, clock);
    }

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        await db.Workspaces.Where(w => w.Slug == Slug).ExecuteDeleteAsync();
        var w = new Workspace { Slug = Slug, Name = "Echo <Test>", Kind = WorkspaceKind.Real, PermissionLevel = PermissionLevel.L2 };
        db.Workspaces.Add(w);
        foreach (var (email, role) in new[] { (DemoSeeder.OwnerEmail, Role.Owner), (DemoSeeder.EditorEmail, Role.Editor) })
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = w.Id, UserId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(), Role = role });
        await db.SaveChangesAsync();
        _ws = w.Id;
    }

    public async Task DisposeAsync()
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>().Workspaces.Where(w => w.Slug == Slug).ExecuteDeleteAsync();
    }

    private async Task<ContentPack> PackAsync(IServiceProvider services, PackStatus status, DateTime now, string title = "n8n adds a new node", int trust = 95)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        var shift = new Shift { WorkspaceId = _ws, StartedBy = "test", StartedAt = now, FinishedAt = now, Status = ShiftStatus.Succeeded, ItemsNew = 12 };
        var topic = new Topic { WorkspaceId = _ws, ShiftId = shift.Id, Title = title, Status = TopicStatus.Picked, Trust = trust, BuiltAt = now, DecidedAt = now, NewestAt = now };
        var pack = new ContentPack { WorkspaceId = _ws, TopicId = topic.Id, Status = status, CreatedAt = now, UpdatedAt = now, WrittenBy = "gemini:test", CheckedBy = "gemini+numbers" };
        db.Shifts.Add(shift);
        await db.SaveChangesAsync();
        db.Topics.Add(topic);
        await db.SaveChangesAsync();
        db.ContentPacks.Add(pack);
        db.Drafts.Add(new Draft { PackId = pack.Id, Channel = ContentChannel.LinkedIn, Body = "Hello.\n\nSources:\nhttps://n8n.io/a\n\n#AI #n8n #Dev", CreatedAt = now });
        await db.SaveChangesAsync();
        return pack;
    }

    private static async Task<T> InAsync<T>(WebApplicationFactory<Program> app, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = app.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    [Fact]
    public async Task Pause_holds_a_due_post_and_resume_releases_it()
    {
        var (app, inbox, _) = App();
        using var _app = app;
        var now = DateTime.UtcNow;
        var pack = await PackAsync(app.Services, PackStatus.Published, now);
        await InAsync(app, async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            db.ScheduledPosts.Add(new ScheduledPost { WorkspaceId = _ws, PackId = pack.Id, Channel = ContentChannel.LinkedIn, DueAt = now.AddMinutes(-5), CreatedAt = now });
            return await db.SaveChangesAsync();
        });
        Task<ScheduleStatus> Status() => InAsync(app, async s => await s.GetRequiredService<SignalDeskDbContext>().ScheduledPosts.Where(p => p.PackId == pack.Id).Select(p => p.Status).SingleAsync());
        Task<int> Run() => InAsync(app, s => s.GetRequiredService<ScheduleService>().RunDueAsync(CancellationToken.None));

        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        (await client.PostAsync($"/api/workspaces/{Slug}/echo/pause", null)).EnsureSuccessStatusCode();
        Assert.Contains("paused", inbox.Sent.Single().Body);
        await Run();
        Assert.Equal(ScheduleStatus.Scheduled, await Status());
        var echo = await client.GetFromJsonAsync<JsonElement>($"/api/workspaces/{Slug}/echo");
        Assert.Equal(1, echo.GetProperty("heldPosts").GetInt32());
        // n8n's scheduled start leaves a paused workspace alone, and doesn't report a failure.
        using var start = new HttpRequestMessage(HttpMethod.Post, $"/api/shifts/start?workspace={Slug}");
        start.Headers.Add("X-Echo-Key", ApiFactory.ShiftKey);
        var res = await client.SendAsync(start);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(Slug, (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paused")[0].GetString());

        var back = await (await client.PostAsync($"/api/workspaces/{Slug}/echo/resume", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("1 held post", back.GetProperty("message").GetString());
        Assert.Equal(1, await Run());
        Assert.Equal(ScheduleStatus.Done, await Status());
    }

    [Fact]
    public async Task The_stand_up_goes_out_once_at_its_time_with_the_right_counts()
    {
        // 25 Dec 2026, 17:59 in India.
        var (app, inbox, clock) = App(new DateTimeOffset(2026, 12, 25, 12, 29, 0, TimeSpan.Zero));
        using var _app = app;
        await PackAsync(app.Services, PackStatus.AwaitingApproval, new DateTime(2026, 12, 25, 1, 0, 0, DateTimeKind.Utc), "A <new> node");
        Task<int> Run() => InAsync(app, s => s.GetRequiredService<EchoReporter>().RunDueAsync(CancellationToken.None));
        List<string> Mine() => inbox.Sent.Select(x => JsonDocument.Parse(x.Body).RootElement.GetProperty("text").GetString()!).Where(t => t.Contains("Echo &lt;Test&gt;", StringComparison.Ordinal)).ToList();

        await Run();
        Assert.Empty(Mine());
        clock.Now = clock.Now.AddMinutes(1);
        inbox.Refuse = true;                       // Telegram is down: tried again at the next tick
        await Run();
        inbox.Refuse = false;
        inbox.Sent.Clear();
        clock.Now = clock.Now.AddMinutes(1);
        await Run();
        await Run();
        var text = Assert.Single(Mine());
        Assert.Contains("Read 12 new stories, shortlisted 1, 1 picked by you, drafted 1.", text);
        Assert.Contains("Approve the LinkedIn post: A &lt;new&gt; node", text);
        clock.Now = clock.Now.AddHours(8);         // after midnight: yesterday's is not sent late
        inbox.Sent.Clear();
        await Run();
        Assert.Empty(Mine());
        await InAsync(app, async s => await s.GetRequiredService<SignalDeskDbContext>().EchoReports.Where(r => r.WorkspaceId != _ws).ExecuteDeleteAsync());
    }

    [Fact]
    public async Task The_weekly_report_covers_last_week_and_goes_out_on_Monday()
    {
        var (app, inbox, _) = App(new DateTimeOffset(2026, 12, 28, 3, 31, 0, TimeSpan.Zero));   // Monday 09:01 in India
        using var _app = app;
        var thursday = new DateTime(2026, 12, 24, 6, 0, 0, DateTimeKind.Utc);
        var pack = await PackAsync(app.Services, PackStatus.Published, thursday, "Story & more");
        await InAsync(app, async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            db.EchoSettings.Add(new EchoSettings { WorkspaceId = _ws, ReportEmail = "me@example.com", StandupEnabled = false });
            db.Publications.Add(new Publication { WorkspaceId = _ws, PackId = pack.Id, Channel = ContentChannel.LinkedIn, Succeeded = true, Url = "https://linkedin.com/x?a=1&b=2", CreatedAt = thursday });
            db.CostEntries.Add(new CostEntry { WorkspaceId = _ws, PackId = pack.Id, Provider = "elevenlabs", Item = "tts", Unit = "characters", Credits = 1500, EstimatedUsd = 0.25m, CreatedAt = thursday });
            return await db.SaveChangesAsync();
        });
        for (var i = 0; i < 2; i++) await InAsync(app, s => s.GetRequiredService<EchoReporter>().RunDueAsync(CancellationToken.None));
        var mail = Assert.Single(inbox.Sent, x => x.Url == "https://api.brevo.com/v3/smtp/email");
        Assert.Equal("brevo-test", mail.Key);
        var body = JsonDocument.Parse(mail.Body).RootElement;
        Assert.Equal("Echo's week, 21 Dec – 27 Dec 2026: 1 story published", body.GetProperty("subject").GetString());
        Assert.Equal("hello@example.com", body.GetProperty("sender").GetProperty("email").GetString());
        var html = body.GetProperty("htmlContent").GetString()!;
        Assert.Contains("Story &amp; more", html);
        Assert.Contains("href=\"https://linkedin.com/x?a=1&amp;b=2\"", html);
        Assert.Contains("$0.25", html);
        Assert.False(body.TryGetProperty("textContent", out var _));
        await InAsync(app, async s => await s.GetRequiredService<SignalDeskDbContext>().EchoReports.Where(r => r.WorkspaceId != _ws).ExecuteDeleteAsync());
    }

    [Fact]
    public async Task A_draft_can_be_discarded_and_brought_back_and_Echo_never_asks_to_approve_what_it_advises_against()
    {
        var now = DateTime.UtcNow;
        var (app, inbox, _) = App();
        using var _app = app;
        var weak = await PackAsync(app.Services, PackStatus.AwaitingApproval, now, "Thin story", trust: 30);
        var good = await PackAsync(app.Services, PackStatus.AwaitingApproval, now, "Good story");
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        async Task<List<string>> WaitingAsync() => (await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{Slug}/echo/standup")).GetProperty("waiting").EnumerateArray().Select(x => x.GetProperty("text").GetString()!).ToList();
        Assert.Equal(["Approve the LinkedIn post: Good story", "Discard, or look at why Echo would not post it: Thin story"], (await WaitingAsync()).Order());

        // From the phone: discarded, its message says so and offers the way back.
        await InAsync(app, async s => await s.GetRequiredService<SignalDeskDbContext>().ContentPacks.Where(p => p.Id == weak.Id).ExecuteUpdateAsync(u => u.SetProperty(p => p.TelegramMessageId, 7)));
        async Task TapAsync(string data)
        {
            using var update = JsonDocument.Parse($$"""{"callback_query":{"id":"cb","from":{"id":{{ApiFactory.TelegramOwner}}},"message":{"message_id":7},"data":"{{data}}"} }""");
            await InAsync(app, s => s.GetRequiredService<TelegramUpdateHandler>().HandleAsync(update.RootElement));
        }
        await TapAsync($"pd:{weak.Id:N}");
        Assert.Contains(inbox.Sent, x => x.Url.EndsWith("/editMessageText", StringComparison.Ordinal) && x.Body.Contains($"pb:{weak.Id:N}", StringComparison.Ordinal) && x.Body.Contains("Discarded", StringComparison.Ordinal));
        Assert.Equal(["Approve the LinkedIn post: Good story"], await WaitingAsync());
        var url = $"/api/workspaces/{Slug}/packs/{weak.Id}";
        foreach (var no in new[] { "approve", "regenerate", "render" }) Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"{url}/{no}", null)).StatusCode);
        await TapAsync($"pb:{weak.Id:N}");
        Assert.Equal("AwaitingApproval", (await owner.GetFromJsonAsync<JsonElement>(url)).GetProperty("status").GetString());

        // On the web: the owner only, and never while a post of it is planned or out.
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync($"{url}/discard", null)).StatusCode);
        (await owner.PostAsync($"{url}/discard", null)).EnsureSuccessStatusCode();
        await InAsync(app, async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            db.ScheduledPosts.Add(new ScheduledPost { WorkspaceId = _ws, PackId = good.Id, Channel = ContentChannel.LinkedIn, DueAt = now.AddDays(1), CreatedAt = now, CreatedBy = "test" });
            return await db.SaveChangesAsync();
        });
        var refused = await owner.PostAsync($"/api/workspaces/{Slug}/packs/{good.Id}/discard", null);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("cancel it first", await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_mornings_topics_go_out_by_email_once_and_again_when_it_was_refused()
    {
        var (app, inbox, clock) = App(new DateTimeOffset(2026, 12, 30, 1, 10, 0, TimeSpan.Zero));   // Wednesday 06:40 in India
        using var _app = app;
        List<JsonElement> Mails() => inbox.Sent.Where(x => x.Url.EndsWith("/v3/smtp/email", StringComparison.Ordinal)).Select(x => JsonDocument.Parse(x.Body).RootElement).ToList();
        Task<bool> SendAsync() => InAsync(app, async s => await s.GetRequiredService<EchoReporter>().EmailTopicsAsync(await s.GetRequiredService<SignalDeskDbContext>().Workspaces.AsNoTracking().SingleAsync(w => w.Id == _ws), CancellationToken.None));
        var shift = new Shift { WorkspaceId = _ws, StartedAt = clock.Now.UtcDateTime, FinishedAt = clock.Now.UtcDateTime, Status = ShiftStatus.Succeeded, StartedBy = "test" };
        Topic T(string title, TopicStatus status, int rank, int daysAgo = 0) => new()
        {
            WorkspaceId = _ws, ShiftId = shift.Id, Title = title, Status = status, Rank = rank, Score = 71, Trust = 90, BuiltAt = clock.Now.UtcDateTime.AddDays(-daysAgo), NewestAt = clock.Now.UtcDateTime,
            WhatHappened = "It <happened>.", Links = ["https://www.example.com/a?b=1&c=2", "javascript:alert(1)"],
        };
        await InAsync(app, async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            db.Shifts.Add(shift);
            db.Topics.AddRange(T("Second & last", TopicStatus.Card, 2), T("First story", TopicStatus.Card, 1), T("Came close", TopicStatus.NeedsLook, 3), T("Yesterday's", TopicStatus.Card, 1, daysAgo: 1));
            return await db.SaveChangesAsync();
        });
        Assert.False(await SendAsync());                                 // no address yet
        await InAsync(app, async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            db.EchoSettings.Add(new EchoSettings { WorkspaceId = _ws, ReportEmail = "me@example.com", StandupEnabled = false, ReportEnabled = false });
            return await db.SaveChangesAsync();
        });

        inbox.Refuse = true;
        Assert.False(await SendAsync());
        inbox.Refuse = false;
        inbox.Sent.Clear();
        clock.Now = clock.Now.AddMinutes(1);
        for (var i = 0; i < 2; i++) await InAsync(app, s => s.GetRequiredService<EchoReporter>().RunDueAsync(CancellationToken.None));
        Assert.False(await SendAsync());                                 // a second shift the same day
        var mail = Assert.Single(Mails());
        Assert.Equal("Wed 30 Dec: 2 topics, first \"First story\"", mail.GetProperty("subject").GetString());
        var html = mail.GetProperty("htmlContent").GetString()!;
        Assert.True(html.IndexOf("First story", StringComparison.Ordinal) < html.IndexOf("Second &amp; last", StringComparison.Ordinal));
        Assert.Contains("It &lt;happened&gt;.", html);
        Assert.Contains("href=\"https://www.example.com/a?b=1&amp;c=2\"", html);
        Assert.Contains($"href=\"https://desk.test/topics?ws={Slug}\"", html);
        foreach (var no in new[] { "javascript:", "Came close", "Yesterday" }) Assert.DoesNotContain(no, html);

        // An empty morning says so, and the switch turns it off.
        clock.Now = clock.Now.AddDays(1);
        Assert.True(await SendAsync());
        Assert.Equal("Thu 31 Dec: no topic passed today", Mails()[^1].GetProperty("subject").GetString());
        clock.Now = clock.Now.AddDays(1);
        await InAsync(app, async s => await s.GetRequiredService<SignalDeskDbContext>().EchoSettings.Where(x => x.WorkspaceId == _ws).ExecuteUpdateAsync(u => u.SetProperty(x => x.TopicsEmailEnabled, false)));
        Assert.False(await SendAsync());
        await InAsync(app, async s => await s.GetRequiredService<SignalDeskDbContext>().EchoReports.Where(r => r.WorkspaceId != _ws).ExecuteDeleteAsync());
    }

    [Fact]
    public async Task The_timesheet_adds_up_to_the_cost_entries()
    {
        var (app, _, _) = App();
        using var _app = app;
        await InAsync(app, async s =>
        {
            var work = s.GetRequiredService<WorkLog>();
            await work.RunAsync(_ws, WorkTasks.Topics, "a", null, async () =>
            {
                using var answer = JsonDocument.Parse("""{"usageMetadata":{"promptTokenCount":100000,"candidatesTokenCount":10000,"thoughtsTokenCount":10000}}""");
                // Parallel calls and a task inside the task all count for the outer one.
                await Parallel.ForEachAsync(Enumerable.Range(0, 4), async (_, _) => { await Task.Yield(); WorkMeter.Gemini(answer.RootElement); });
                await work.RunAsync(_ws, WorkTasks.Check, "inner", null, () => { WorkMeter.Gemini(answer.RootElement, search: true); return Task.CompletedTask; });
            });
            Assert.Null(WorkMeter.Current);
            await Assert.ThrowsAsync<InvalidOperationException>(() => work.RunAsync(_ws, WorkTasks.Write, "b", null, () => throw new InvalidOperationException()));
            var db = s.GetRequiredService<SignalDeskDbContext>();
            db.CostEntries.Add(new CostEntry { WorkspaceId = _ws, RenderId = Guid.NewGuid(), Provider = "elevenlabs", Item = "old", Unit = "characters", Credits = 900, EstimatedUsd = 0.15m, CreatedAt = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var t = (await owner.GetFromJsonAsync<Timesheet>($"/api/workspaces/{Slug}/echo/timesheet"))!;
        var ledger = await InAsync(app, async s => await s.GetRequiredService<SignalDeskDbContext>().CostEntries.Where(c => c.WorkspaceId == _ws).SumAsync(c => c.EstimatedUsd));
        Assert.Equal(ledger, t.Usd);
        Assert.Equal(0.55m, t.Usd);                                  // 5 × (0.1 M in + 0.02 M out) = $0.40, and $0.15 from before the timesheet
        Assert.Equal(t.Usd, t.Totals.Sum(x => x.Usd));
        Assert.Equal(5, t.Lines.Single(l => l.Task == WorkTasks.Topics).AiCalls);
        Assert.DoesNotContain(t.Lines, l => l.Task == WorkTasks.Check);
        Assert.False(t.Lines.Single(l => l.Task == WorkTasks.Write).Succeeded);
        Assert.Single(t.Lines, l => l.Task == WorkTasks.Voice);
    }

    [Fact]
    public async Task L3_schedules_a_safe_post_with_notice_and_leaves_the_rest_to_the_owner()
    {
        var (app, inbox, _) = App(new DateTimeOffset(2026, 12, 29, 5, 0, 0, TimeSpan.Zero));     // 10:30 in India
        using var _app = app;
        var now = new DateTime(2026, 12, 29, 4, 0, 0, DateTimeKind.Utc);
        await InAsync(app, async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            await db.Workspaces.Where(w => w.Id == _ws).ExecuteUpdateAsync(u => u.SetProperty(w => w.PermissionLevel, PermissionLevel.L3));
            db.EchoSettings.Add(new EchoSettings { WorkspaceId = _ws, AutoPostTopics = ["n8n"] });
            db.ChannelConnections.Add(new ChannelConnection { WorkspaceId = _ws, Channel = LinkedInConnector.Channel, AccountName = "Me", ExpiresAt = now.AddDays(30), ConnectedAt = now });
            return await db.SaveChangesAsync();
        });
        Task<string?> Try(Guid id) => InAsync(app, async s => await s.GetRequiredService<AutoPoster>().TryAsync((await s.GetRequiredService<ContentPackService>().FindAsync(id, CancellationToken.None))!, CancellationToken.None));

        var weak = await PackAsync(app.Services, PackStatus.AwaitingApproval, now, trust: 85);
        Assert.Contains("trust 85", await Try(weak.Id));
        var good = await PackAsync(app.Services, PackStatus.AwaitingApproval, now);
        Assert.Null(await Try(good.Id));
        Assert.Contains("at 11:00", inbox.Sent[^1].Body);
        var second = await PackAsync(app.Services, PackStatus.AwaitingApproval, now, "n8n again");
        Assert.Contains("another LinkedIn post", await Try(second.Id));

        await InAsync(app, async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            var row = await db.ScheduledPosts.SingleAsync(p => p.WorkspaceId == _ws);
            Assert.Equal((good.Id, new DateTime(2026, 12, 29, 5, 30, 0, DateTimeKind.Utc)), (row.PackId, row.DueAt));
            Assert.Equal("echo", (await db.ContentPacks.SingleAsync(p => p.Id == good.Id)).ApprovedBy);
            var left = await db.ContentPacks.SingleAsync(p => p.Id == weak.Id);
            Assert.Equal(PackStatus.AwaitingApproval, left.Status);
            Assert.Contains(left.Notes, n => n.StartsWith("Echo didn't post this by itself", StringComparison.Ordinal));
            return 0;
        });
    }

    [Fact]
    public async Task Only_the_owner_changes_how_Echo_works()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        object Input(string level, string at = "18:00", string email = "", params string[] topics) => new { permissionLevel = level, standupEnabled = true, standupAt = at, reportEnabled = true, reportEmail = email, autoPostTopics = topics };
        var url = $"/api/workspaces/{Slug}/echo";

        foreach (var path in new[] { "pause", "resume", "standup/send", "report/test", "topics/test" })
            Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync($"{url}/{path}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsJsonAsync($"{url}/settings", Input("L1"))).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await editor.GetFromJsonAsync<JsonElement>(url)).GetProperty("settings").ValueKind);   // the owner's address stays private

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"{url}/settings", Input("L3"))).StatusCode);          // no allowed topics
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"{url}/settings", Input("L9"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"{url}/settings", Input("L2", "6 pm"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"{url}/settings", Input("L2", email: "nobody"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/echo/settings", Input("L3", topics: "ai"))).StatusCode);
        var saved = await owner.PutAsJsonAsync($"{url}/settings", Input("L3", "19:15", "me@example.com", "n8n", "N8N", " mcp "));
        saved.EnsureSuccessStatusCode();
        var echo = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("echo");
        Assert.Equal("L3", echo.GetProperty("permissionLevel").GetString());
        Assert.Equal(["n8n", "mcp"], echo.GetProperty("settings").GetProperty("autoPostTopics").EnumerateArray().Select(x => x.GetString()));

        var demo = await factory.SignedInClientAsync(DemoSeeder.DemoEmail);
        Assert.Equal(HttpStatusCode.NotFound, (await demo.GetAsync(url)).StatusCode);
        foreach (var path in new[] { "", "/standup", "/log", "/timesheet" })
            Assert.Equal(HttpStatusCode.OK, (await demo.GetAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/echo{path}")).StatusCode);
    }
}
