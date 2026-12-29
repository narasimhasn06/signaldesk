using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Echo;
using SignalDesk.Infrastructure.Metrics;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Telegram;
using SignalDesk.Infrastructure.Seed;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Tests;

/// <summary>Day 12 against the database and the fake channels: reading, typing in, learning, and who may do it. Uses its own workspace.</summary>
[Collection(ApiCollection.Name)]
public class MetricsApiTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Slug = "metrics-test";
    private static readonly DateTime Start = new(2026, 12, 26, 2, 0, 0, DateTimeKind.Utc);   // Saturday 07:30 in India
    private readonly Clock _clock = new() { Now = Start };
    private WebApplicationFactory<Program> _app = null!;
    private readonly HardeningApiTests.Phone _phone = new();
    private Guid _ws;

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    public async Task InitializeAsync()
    {
        _app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(_clock);
            s.Configure<TelegramOptions>(o => { o.BotToken = "123:TEST"; o.OwnerChatId = "1"; o.UpdatesMode = "webhook"; });
            s.AddHttpClient(TelegramClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _phone);
        }));
        await In(async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            await db.Workspaces.Where(w => w.Slug == Slug).ExecuteDeleteAsync();
            var w = new Workspace { Slug = Slug, Name = "Metrics", Kind = WorkspaceKind.Real, PermissionLevel = PermissionLevel.L2 };
            db.Workspaces.Add(w);
            foreach (var (email, role) in new[] { (DemoSeeder.OwnerEmail, Role.Owner), (DemoSeeder.EditorEmail, Role.Editor) })
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = w.Id, UserId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(), Role = role });
            var protector = s.GetRequiredService<TokenProtector>();
            foreach (var (channel, account, token) in new[] { (YouTubeConnector.Channel, FakeYouTube.ChannelId, FakeYouTube.Refresh), (InstagramConnector.Channel, FakeInstagram.UserId, FakeInstagram.Token) })
                db.ChannelConnections.Add(new ChannelConnection { WorkspaceId = w.Id, Channel = channel, AccountId = account, AccountName = account, ProtectedToken = protector.Protect(token), ExpiresAt = Start.AddYears(1), ConnectedAt = Start });
            await db.SaveChangesAsync();
            _ws = w.Id;
            return 0;
        });
        (factory.YouTube.PrivacyNow, factory.YouTube.PublishAt, factory.YouTube.Views, factory.Instagram.Insights) = ("private", null, 120, true);
    }

    public async Task DisposeAsync()
    {
        (factory.YouTube.PrivacyNow, factory.YouTube.PublishAt) = ("private", null);
        await In(s => s.GetRequiredService<SignalDeskDbContext>().Workspaces.Where(w => w.Slug == Slug).ExecuteDeleteAsync());
        await _app.DisposeAsync();
    }

    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = _app.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private Task Tick() => In(async s =>
    {
        await s.GetRequiredService<MetricsReader>().RunDueAsync(CancellationToken.None);
        await s.GetRequiredService<WeightCoach>().RunDueAsync(CancellationToken.None);
        return 0;
    });

    private Task<string> Standup() => In(async s =>
    {
        var x = await s.GetRequiredService<EchoDesk>().StandupAsync(await s.GetRequiredService<SignalDeskDbContext>().Workspaces.SingleAsync(w => w.Id == _ws), CancellationToken.None);
        return $"{x.Yesterday}|{x.Today}|{string.Join(";", x.Next)}|{string.Join(";", x.Waiting.Select(i => i.Text))}";
    });

    /// <summary>A pack with posts: (channel, external id, privacy).</summary>
    private Task<Guid> Pack(DateTime at, string title, double depth, params (ContentChannel Channel, string? Id, long? Views)[] posts) => In(async s =>
    {
        var db = s.GetRequiredService<SignalDeskDbContext>();
        var shift = new Shift { WorkspaceId = _ws, StartedBy = "test", StartedAt = at, FinishedAt = at, Status = ShiftStatus.Succeeded };
        db.Shifts.Add(shift);
        await db.SaveChangesAsync();
        object Part(string f, double share, int max) => new { factor = f, points = share * max, max, reason = "" };
        var topic = new Topic
        {
            WorkspaceId = _ws, ShiftId = shift.Id, Title = title, Status = TopicStatus.Picked, BuiltAt = at, NewestAt = at,
            Breakdown = JsonSerializer.Serialize(new[] { Part("Recency", 1 - depth, 20), Part("Sources", 0.5, 25), Part("Depth", depth, 20), Part("Audience fit", 0.5, 20), Part("Novelty", 1, 15) }),
        };
        db.Topics.Add(topic);
        await db.SaveChangesAsync();
        var pack = new ContentPack { WorkspaceId = _ws, TopicId = topic.Id, Status = PackStatus.Published, CreatedAt = at, UpdatedAt = at };
        db.ContentPacks.Add(pack);
        await db.SaveChangesAsync();
        foreach (var (channel, id, views) in posts)
        {
            var p = new Publication { WorkspaceId = _ws, PackId = pack.Id, Channel = channel, Succeeded = true, ExternalId = id, Url = "https://x.test/1", CreatedAt = at, Privacy = channel == ContentChannel.YouTube ? "private" : null };
            db.Publications.Add(p);
            await db.SaveChangesAsync();
            if (views is not null) db.MetricReadings.Add(new MetricReading { WorkspaceId = _ws, PublicationId = p.Id, ReadAt = at > Start ? at.AddDays(1) : at.AddDays(2), Views = views });
        }
        await db.SaveChangesAsync();
        return pack.Id;
    });

    private async Task<HttpClient> Client(string email)
    {
        var signedIn = await factory.SignedInClientAsync(email);
        var c = _app.CreateClient();
        c.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return c;
    }

    [Fact]
    public async Task A_scheduled_Short_counts_from_the_moment_YouTube_shows_it()
    {
        await Pack(Start.AddMinutes(-30), "Short story", 0.5, (ContentChannel.YouTube, FakeYouTube.VideoId, null));
        Assert.Contains("|Drafted 1, uploaded 1 Short to YouTube (not public yet).||Make the Short public on YouTube: Short story", await Standup());

        factory.YouTube.PublishAt = "2026-12-26T13:00:00Z";
        await Tick();
        Assert.Contains("|YouTube: Short story, today at 18:30|", await Standup());
        Assert.DoesNotContain("Make the Short public", await Standup());

        var calls = factory.YouTube.Calls.Count;
        _clock.Now = Start.AddMinutes(10);           // asked again only after half an hour
        await Tick();
        Assert.Equal(calls, factory.YouTube.Calls.Count);

        (factory.YouTube.PrivacyNow, factory.YouTube.PublishAt, factory.YouTube.PublishedAt) = ("public", null, "2026-12-26T13:00:00Z");
        _clock.Now = new DateTime(2026, 12, 26, 13, 20, 0, DateTimeKind.Utc);
        await Tick();
        Assert.Contains("|Drafted 1, published 1 (YouTube).|", await Standup());
        _clock.Now = _clock.Now.AddDays(1);
        Assert.StartsWith("Drafted 1, published 1 (YouTube).|", await Standup());
    }

    [Fact]
    public async Task A_timed_Short_that_stays_private_is_reported_once()
    {
        await Pack(Start.AddMinutes(-30), "Stuck <Short>", 0.5, (ContentChannel.YouTube, FakeYouTube.VideoId, null));
        factory.YouTube.PublishAt = "2026-12-26T13:00:00Z";
        await Tick();
        factory.YouTube.PublishAt = null;            // YouTube drops the time once it has passed, and says private all the same
        _clock.Now = new DateTime(2026, 12, 26, 13, 10, 0, DateTimeKind.Utc);
        await Tick();
        Assert.Empty(_phone.Texts);                  // ten minutes late is no problem yet
        for (var i = 1; i <= 3; i++)
        {
            _clock.Now = _clock.Now.AddMinutes(31);
            await Tick();
        }
        var text = Assert.Single(_phone.Texts);
        Assert.Contains("Still private on YouTube", text);
        Assert.Contains("Stuck &lt;Short&gt;", text);
        Assert.Contains("26 Dec, 18:30", text);
    }

    [Fact]
    public async Task The_comment_to_pin_reaches_the_phone_once_when_the_Short_goes_public()
    {
        var pack = await Pack(Start.AddMinutes(-30), "Pinned", 0.5, (ContentChannel.YouTube, FakeYouTube.VideoId, null));
        await In(async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            db.Drafts.Add(new Draft { PackId = pack, Channel = ContentChannel.YouTube, Version = 1, Title = "T", Body = "B", Comment = "Old words", IsCurrent = false, CreatedAt = Start });
            db.Drafts.Add(new Draft { PackId = pack, Channel = ContentChannel.YouTube, Version = 2, Title = "T", Body = "B", Comment = "Measured by <Acme>.\n\nWould you use it?", CreatedAt = Start });
            return await db.SaveChangesAsync();
        });
        await Tick();
        Assert.Empty(_phone.Texts);                  // still private: nobody can comment yet
        (factory.YouTube.PrivacyNow, factory.YouTube.PublishedAt) = ("public", "2026-12-26T13:00:00Z");
        for (var i = 1; i <= 3; i++)
        {
            _clock.Now = Start.AddMinutes(35 * i);    // the third one is the 08:00 reading
            await Tick();
        }
        var text = Assert.Single(_phone.Texts);
        Assert.Contains("<code>Measured by &lt;Acme&gt;.\n\nWould you use it?</code>", text);
        Assert.Contains("Pin", text);
    }

    [Fact]
    public async Task The_morning_run_reads_every_channel_once_a_day()
    {
        factory.YouTube.PrivacyNow = "public";
        await Pack(Start.AddDays(-3), "Both", 0.5, (ContentChannel.YouTube, FakeYouTube.VideoId, null), (ContentChannel.Instagram, FakeInstagram.MediaId, null), (ContentChannel.LinkedIn, "urn:li:share:1", null));
        await Tick();                                 // 07:30 with no earlier run: too early today
        Task<int> Count() => In(s => s.GetRequiredService<SignalDeskDbContext>().MetricReadings.CountAsync(m => m.WorkspaceId == _ws));
        Assert.Equal(0, await Count());
        _clock.Now = Start.AddMinutes(31);
        await Tick();
        await Tick();
        Assert.Equal(2, await Count());
        factory.YouTube.Views = 180;
        _clock.Now = _clock.Now.AddDays(1);
        await Tick();
        Assert.Equal(4, await Count());

        var owner = await Client(DemoSeeder.OwnerEmail);
        var m = await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{Slug}/metrics?days=30");
        var o = m.GetProperty("overview");
        Assert.Equal(300, o.GetProperty("views").GetInt64());                 // YouTube's 180 are never added to another channel's
        Assert.Equal(JsonValueKind.Null, o.GetProperty("posts").EnumerateArray().Single(p => p.GetProperty("channel").GetString() == "YouTube").GetProperty("engagement").ValueKind);
        var ch = o.GetProperty("channels").EnumerateArray().ToDictionary(c => c.GetProperty("channel").GetString()!);
        Assert.Equal([120, 180], ch["YouTube"].GetProperty("trend").EnumerateArray().Select(d => d.GetProperty("views").GetInt32()));
        Assert.Equal((41, JsonValueKind.Null, JsonValueKind.Null), (ch["YouTube"].GetProperty("followers").GetInt32(), ch["YouTube"].GetProperty("followerChange").ValueKind, ch["YouTube"].GetProperty("engagement").ValueKind));
        Assert.Equal(19, ch["Instagram"].GetProperty("followers").GetInt32());
        var reel = o.GetProperty("posts").EnumerateArray().Single(p => p.GetProperty("channel").GetString() == "Instagram");
        Assert.Equal((300, 250, 4), (reel.GetProperty("views").GetInt32(), reel.GetProperty("reach").GetInt32(), reel.GetProperty("saves").GetInt32()));
        Assert.Equal(JsonValueKind.Null, reel.GetProperty("shares").ValueKind);   // not there yet is not zero
        Assert.Equal(JsonValueKind.Null, ch["LinkedIn"].GetProperty("engagement").ValueKind);
        Assert.Equal(0, m.GetProperty("notes").GetArrayLength());
    }

    private Task<(int YouTube, int Subscribers, bool Instagram)> Stored() => In(async s =>
    {
        var db = s.GetRequiredService<SignalDeskDbContext>();
        IQueryable<MetricReading> Of(ContentChannel c) => db.MetricReadings.Where(m => m.WorkspaceId == _ws && db.Publications.Any(p => p.Id == m.PublicationId && p.Channel == c));
        return (await Of(ContentChannel.YouTube).CountAsync(), await db.FollowerReadings.CountAsync(f => f.WorkspaceId == _ws && f.Channel == ContentChannel.YouTube), await Of(ContentChannel.Instagram).AnyAsync());
    });

    [Fact]
    public async Task YouTubes_numbers_go_with_the_video_and_with_the_permission()
    {
        factory.YouTube.PrivacyNow = "public";
        await Pack(Start.AddDays(-3), "Both", 0.5, (ContentChannel.YouTube, FakeYouTube.VideoId, null), (ContentChannel.Instagram, FakeInstagram.MediaId, null));
        await Pack(Start.AddDays(-60), "Old and deleted", 0.5, (ContentChannel.YouTube, "goneVideo01", 70));
        Assert.Equal((1, 0, false), await Stored());
        _clock.Now = Start.AddHours(1);
        await Tick();
        Assert.Equal((1, 1, true), await Stored());         // the deleted video's number is gone, the new one is in

        // No working permission: kept for 30 days, then deleted. Instagram's stay.
        await In(s => s.GetRequiredService<SignalDeskDbContext>().ChannelConnections.Where(c => c.WorkspaceId == _ws && c.Channel == YouTubeConnector.Channel).ExecuteUpdateAsync(u => u.SetProperty(c => c.ExpiresAt, Start)));
        _clock.Now = Start.AddDays(20).AddHours(1);
        await Tick();
        Assert.Equal((1, 1, true), await Stored());
        _clock.Now = Start.AddDays(32).AddHours(1);
        await Tick();
        Assert.Equal((0, 0, true), await Stored());
    }

    [Fact]
    public async Task Disconnecting_YouTube_deletes_its_numbers()
    {
        factory.YouTube.PrivacyNow = "public";
        await Pack(Start.AddDays(-3), "Both", 0.5, (ContentChannel.YouTube, FakeYouTube.VideoId, null), (ContentChannel.Instagram, FakeInstagram.MediaId, null));
        _clock.Now = Start.AddHours(1);
        await Tick();
        Assert.Equal((1, 1, true), await Stored());
        var owner = await Client(DemoSeeder.OwnerEmail);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/workspaces/{Slug}/channels/youtube")).StatusCode);
        Assert.Equal((0, 0, true), await Stored());
    }

    [Fact]
    public async Task A_missing_permission_or_a_dead_channel_leaves_a_note_and_the_rest_is_read()
    {
        factory.Instagram.Insights = false;
        await Pack(Start.AddDays(-3), "Reel", 0.5, (ContentChannel.Instagram, FakeInstagram.MediaId, null), (ContentChannel.YouTube, FakeYouTube.VideoId, null));
        await In(async s =>
        {
            var db = s.GetRequiredService<SignalDeskDbContext>();
            return await db.ChannelConnections.Where(c => c.WorkspaceId == _ws && c.Channel == YouTubeConnector.Channel).ExecuteUpdateAsync(u => u.SetProperty(c => c.ExpiresAt, Start.AddDays(-1)));
        });
        _clock.Now = Start.AddHours(1);
        var owner = await Client(DemoSeeder.OwnerEmail);
        var r = await (await owner.PostAsync($"/api/workspaces/{Slug}/metrics/read", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Read the numbers of 1 post.", r.GetProperty("message").GetString());
        var notes = r.GetProperty("metrics").GetProperty("notes").EnumerateArray().Select(n => n.GetString()!).ToList();
        Assert.Contains(notes, n => n.Contains("instagram_manage_insights", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.StartsWith("YouTube could not be read", StringComparison.Ordinal));
        var post = r.GetProperty("metrics").GetProperty("overview").GetProperty("posts")[0];
        Assert.Equal((9, JsonValueKind.Null), (post.GetProperty("likes").GetInt32(), post.GetProperty("views").ValueKind));
        var again = await (await owner.PostAsync($"/api/workspaces/{Slug}/metrics/read", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Read less than a minute ago.", again.GetProperty("message").GetString());
    }

    [Fact]
    public async Task The_owner_types_in_LinkedIns_numbers()
    {
        await Pack(Start.AddDays(-3), "Post", 0.5, (ContentChannel.LinkedIn, "urn:li:share:1", null), (ContentChannel.Instagram, FakeInstagram.MediaId, null));
        var owner = await Client(DemoSeeder.OwnerEmail);
        var posts = (await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{Slug}/metrics")).GetProperty("overview").GetProperty("posts").EnumerateArray()
            .ToDictionary(p => p.GetProperty("channel").GetString()!, p => $"/api/workspaces/{Slug}/metrics/posts/{p.GetProperty("id").GetGuid()}");
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(posts["LinkedIn"], new { likes = 3 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(posts["LinkedIn"], new { views = -1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(posts["Instagram"], new { views = 5 })).StatusCode);
        var editor = await Client(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsJsonAsync(posts["LinkedIn"], new { views = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync($"/api/workspaces/{Slug}/metrics")).StatusCode);

        var res = await (await owner.PostAsJsonAsync(posts["LinkedIn"], new { views = 200, likes = 5, comments = 1 })).Content.ReadFromJsonAsync<JsonElement>();
        var post = res.GetProperty("metrics").GetProperty("overview").GetProperty("posts")[0];
        Assert.Equal((200, 0.03, true), (post.GetProperty("views").GetInt32(), post.GetProperty("engagement").GetDouble(), post.GetProperty("byHand").GetBoolean()));
    }

    [Fact]
    public async Task On_Monday_Echo_learns_once_and_the_owner_can_put_the_weights_back()
    {
        for (var i = 0; i < 9; i++) await Pack(Start.AddDays(-20 + i), $"S{i}", i / 9.0, (ContentChannel.LinkedIn, $"urn:li:share:{i}", 100 + 10 * i));
        await Pack(Start.AddDays(1), "Too fresh", 0, (ContentChannel.LinkedIn, "urn:li:share:x", 9999));
        _clock.Now = new DateTime(2026, 12, 28, 3, 1, 0, DateTimeKind.Utc);   // Monday 08:31
        await Tick();
        await Tick();
        var owner = await Client(DemoSeeder.OwnerEmail);
        async Task<JsonElement> Learning() => (await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{Slug}/metrics")).GetProperty("learning");
        static int[] W(JsonElement e, string k) => [.. e.GetProperty(k).EnumerateArray().Select(x => x.GetInt32())];
        var l = await Learning();
        Assert.Equal([18, 25, 22, 20, 15], W(l, "weights"));
        Assert.Equal([20, 25, 20, 20, 15], W(l, "ownerWeights"));
        var review = Assert.Single(l.GetProperty("reviews").EnumerateArray());
        Assert.Equal(9, review.GetProperty("stories").GetInt32());

        (await owner.PostAsync($"/api/workspaces/{Slug}/metrics/learning/reset", null)).EnsureSuccessStatusCode();
        l = await Learning();
        Assert.Equal([20, 25, 20, 20, 15], W(l, "weights"));
        Assert.Equal(JsonValueKind.Null, l.GetProperty("ownerWeights").ValueKind);

        (await owner.PutAsJsonAsync($"/api/workspaces/{Slug}/metrics/learning", new { enabled = false })).EnsureSuccessStatusCode();
        _clock.Now = _clock.Now.AddDays(7);
        await Tick();
        Assert.Single((await Learning()).GetProperty("reviews").EnumerateArray());
    }
}
