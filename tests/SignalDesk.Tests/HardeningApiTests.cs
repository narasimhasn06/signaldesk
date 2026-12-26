using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Metrics;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Providers;
using SignalDesk.Infrastructure.Seed;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Tests;

/// <summary>Day 12 Part B against the database: the failure drill's alerts, the reminder, the paste box, the activity page and the site rules.</summary>
[Collection(ApiCollection.Name)]
public class HardeningApiTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Slug = "hardening-test";
    private readonly Clock _clock = new() { Now = new(2026, 12, 27, 5, 0, 0, DateTimeKind.Utc) };   // 10:30 in India
    private readonly Phone _phone = new();
    private WebApplicationFactory<Program> _app = null!;
    private Guid _ws;
    private Guid _post;

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    internal sealed class Phone : HttpMessageHandler
    {
        public List<string> Texts { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var d = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Texts.Add(d.RootElement.GetProperty("text").GetString()!);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"result":{"message_id":7}}""") };
        }
        protected override void Dispose(bool disposing) { }
    }

    public async Task InitializeAsync()
    {
        _app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(_clock);
            s.Configure<TelegramOptions>(o => { o.BotToken = "123:TEST"; o.OwnerChatId = "1"; o.UpdatesMode = "webhook"; });
            s.Configure<ProviderOptions>(o => o.BreakerFailures = 2);
            s.AddHttpClient(TelegramClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _phone);
        }));
        await In(async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            await db.Workspaces.Where(w => w.Slug == Slug).ExecuteDeleteAsync();
            var w = new Workspace { Slug = Slug, Name = "Hardening", Kind = WorkspaceKind.Real, PermissionLevel = PermissionLevel.L2 };
            db.Workspaces.Add(w);
            foreach (var (email, role) in new[] { (DemoSeeder.OwnerEmail, Role.Owner), (DemoSeeder.EditorEmail, Role.Editor) })
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = w.Id, UserId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(), Role = role });
            var at = _clock.Now.AddHours(-49);
            var shift = new Shift { WorkspaceId = w.Id, StartedBy = "test", StartedAt = at, FinishedAt = at, Status = ShiftStatus.Succeeded };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();
            var topic = new Topic { WorkspaceId = w.Id, ShiftId = shift.Id, Title = "A <new> model", Status = TopicStatus.Picked, BuiltAt = at, NewestAt = at };
            db.Topics.Add(topic);
            await db.SaveChangesAsync();
            var pack = new ContentPack { WorkspaceId = w.Id, TopicId = topic.Id, Status = PackStatus.Published, CreatedAt = at, UpdatedAt = at };
            db.ContentPacks.Add(pack);
            await db.SaveChangesAsync();
            db.Drafts.Add(new Draft { PackId = pack.Id, Channel = ContentChannel.LinkedIn, Version = 1, Body = "A 95B model on a Mac, in about 23 GiB of RAM.\n\nMore.", CreatedBy = "echo", CreatedAt = at });
            var p = new Publication { WorkspaceId = w.Id, PackId = pack.Id, Channel = ContentChannel.LinkedIn, Succeeded = true, ExternalId = "urn:li:share:9", Url = "https://www.linkedin.com/feed/update/urn:li:share:9", CreatedAt = at };
            db.Publications.Add(p);
            await db.SaveChangesAsync();
            (_ws, _post) = (w.Id, p.Id);
            return 0;
        });
    }

    public async Task DisposeAsync()
    {
        await In(s => s.GetRequiredService<SignalDeskDbContext>().Workspaces.Where(w => w.Slug == Slug).ExecuteDeleteAsync());
        await In(s => s.GetRequiredService<SignalDeskDbContext>().ProviderCalls.ExecuteDeleteAsync());
        await _app.DisposeAsync();
    }

    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = _app.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private async Task<HttpClient> Client(string email)
    {
        var signedIn = await factory.SignedInClientAsync(email);
        var c = _app.CreateClient();
        c.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return c;
    }

    private Task<int> Remind() => In(s => s.GetRequiredService<LinkedInReminder>().RunDueAsync(CancellationToken.None));

    [Fact]
    public async Task A_service_going_down_and_coming_back_reaches_the_phone_once_each()
    {
        var monitor = _app.Services.GetRequiredService<ProviderMonitor>();
        ProviderCall Call(int status, string? error) => new() { At = _clock.Now, Provider = Providers.Gemini, Method = "POST", Target = "g.test/x", Status = status, Error = error, RequestId = "abc" };
        for (var i = 0; i < 2; i++) monitor.Record(Call(503, "HTTP 503"), true, false);
        Task<int> Alert() => In(s => s.GetRequiredService<ProviderWatch>().AlertAsync(CancellationToken.None));
        await Alert();
        await Alert();
        Assert.Contains("Gemini is not answering", Assert.Single(_phone.Texts));
        _clock.Now = _clock.Now.AddMinutes(3);
        Assert.Null(monitor.Blocked(Providers.Gemini));
        monitor.Record(Call(200, null), false, false);
        await Alert();
        Assert.Equal(2, _phone.Texts.Count);
        Assert.Contains("Gemini is back", _phone.Texts[1]);

        await In(s => s.GetRequiredService<ProviderWatch>().StoreAsync(CancellationToken.None));
        var owner = await Client(DemoSeeder.OwnerEmail);
        var bad = await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{Slug}/services/calls?provider=Gemini&problems=true&requestId=abc");
        Assert.Equal(2, bad.GetArrayLength());
        var health = await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{Slug}/services");
        Assert.Equal("Working", health.EnumerateArray().Single(h => h.GetProperty("provider").GetString() == "Gemini").GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await (await Client(DemoSeeder.EditorEmail)).GetAsync($"/api/workspaces/{Slug}/services")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/services/calls")).StatusCode);

        _clock.Now = _clock.Now.AddDays(31);
        Assert.Equal(3, await In(async s =>
        {
            var before = await s.GetRequiredService<SignalDeskDbContext>().ProviderCalls.CountAsync(c => c.Provider == Providers.Gemini);
            await s.GetRequiredService<ProviderWatch>().CleanAsync(CancellationToken.None);
            return before - await s.GetRequiredService<SignalDeskDbContext>().ProviderCalls.CountAsync(c => c.Provider == Providers.Gemini);
        }));
    }

    [Fact]
    public async Task The_numbers_are_asked_for_once_in_the_daytime()
    {
        _clock.Now = new(2026, 12, 27, 2, 0, 0, DateTimeKind.Utc);    // 07:30: too early
        Assert.Equal(0, await Remind());
        _clock.Now = new(2026, 12, 27, 5, 0, 0, DateTimeKind.Utc);
        Assert.Equal(1, await Remind());
        Assert.Equal(0, await Remind());
        var text = Assert.Single(_phone.Texts);
        Assert.Contains("A &lt;new&gt; model", text);
        Assert.Contains($"/metrics?post={_post}", text);
    }

    [Fact]
    public async Task Numbers_already_in_need_no_reminder()
    {
        await In(async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            db.MetricReadings.Add(new MetricReading { WorkspaceId = _ws, PublicationId = _post, ReadAt = _clock.Now.AddMinutes(-30), Views = 5 });
            return await db.SaveChangesAsync();
        });
        Assert.Equal(0, await Remind());
        Assert.Empty(_phone.Texts);
    }

    [Fact]
    public async Task Pasting_fills_the_numbers_and_notices_another_post()
    {
        var owner = await Client(DemoSeeder.OwnerEmail);
        var url = $"/api/workspaces/{Slug}/metrics/posts/{_post}/paste";
        const string numbers = "\nDiscovery\n303\nImpressions\nEngagement\nReactions\n1\nComments\n0\nReposts\n0";
        var ok = await (await owner.PostAsJsonAsync(url, new { text = "A 95B model on a Mac, in about 23 GiB of RAM." + numbers })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((303, 1), (ok.GetProperty("numbers").GetProperty("views").GetInt32(), ok.GetProperty("numbers").GetProperty("likes").GetInt32()));
        Assert.Equal(JsonValueKind.Null, ok.GetProperty("warning").ValueKind);
        var other = await (await owner.PostAsJsonAsync(url, new { text = "Something else entirely" + numbers })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("right one", other.GetProperty("warning").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(url, new { text = "hello" })).StatusCode);
        Assert.Equal(0, await In(s => s.GetRequiredService<SignalDeskDbContext>().MetricReadings.CountAsync(m => m.PublicationId == _post)));
    }

    [Fact]
    public async Task The_activity_page_filters_and_the_test_alert_arrives()
    {
        await In(async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            var owner = (await db.Users.SingleAsync(u => u.Email == DemoSeeder.OwnerEmail)).Id.ToString();
            db.ActivityLog.AddRange(
                new ActivityLogEntry { WorkspaceId = _ws, Actor = "echo", Action = ActivityActions.PackInstagramFailed, Details = """{"error":"100% refused"}""", RequestId = "r-9" },
                new ActivityLogEntry { WorkspaceId = _ws, Actor = owner, Action = ActivityActions.PackApproved });
            return await db.SaveChangesAsync();
        });
        var c = await Client(DemoSeeder.OwnerEmail);
        async Task<JsonElement> Get(string query) => await c.GetFromJsonAsync<JsonElement>($"/api/workspaces/{Slug}/activity{query}");
        Assert.Equal("Approved the LinkedIn post", Assert.Single((await Get("?who=people&q=pack.approved")).EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal(1, (await Get("?who=problems")).GetArrayLength());
        Assert.Equal(1, (await Get("?q=100%25")).GetArrayLength());
        Assert.Equal(1, (await Get("?q=r-9")).GetArrayLength());
        Assert.Equal(0, (await Get("?q=1%25refused")).GetArrayLength());
        (await c.PostAsync($"/api/workspaces/{Slug}/services/test-alert", null)).EnsureSuccessStatusCode();
        Assert.Contains("Test alert", Assert.Single(_phone.Texts));
    }

    [Fact]
    public async Task Sites_are_saved_clean_and_wrong_ones_refused()
    {
        var c = await Client(DemoSeeder.OwnerEmail);
        object Body(string site) => new { weightRecency = 20, weightSources = 25, weightDepth = 20, weightFit = 20, weightNovelty = 15, cardsPerBuild = 6, sendToTelegram = true, blockedSites = new[] { site } };
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/workspaces/{Slug}/topic-settings", Body("nonsense"))).StatusCode);
        var s = await (await c.PutAsJsonAsync($"/api/workspaces/{Slug}/topic-settings", Body("https://www.Spam.com/x"))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("spam.com", s.GetProperty("blockedSites")[0].GetString());
    }
}
