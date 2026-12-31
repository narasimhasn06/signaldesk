using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Radar;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Radar;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

/// <summary>Day 3: a whole shift against the fake web (FakeNewsWeb), plus who may start it and edit sources.</summary>
[Collection(ApiCollection.Name)]
public class RadarApiTests(ApiFactory factory)
{
    public sealed record SourceRunBody(Guid SourceId, string Name, string Kind, string Status, int Fetched, int Kept, string? Error, long Ms);
    public sealed record ShiftBody(Guid Id, string Workspace, string Trigger, string StartedBy, DateTime StartedAt, DateTime? FinishedAt,
        string Status, int SourcesTotal, int SourcesFailed, int SourcesSkipped, int ItemsFetched, int ItemsFiltered, int ItemsNew,
        int ItemsMerged, List<SourceRunBody> Sources, Dictionary<string, int> Filtered);
    public sealed record NewsBody(Guid Id, string Title, string Summary, string Url, DateTime PublishedAt, DateTime FirstSeenAt,
        List<string> Sources, int MaxSourceWeight, string Origin);
    public sealed record SourceBody(Guid Id, string Name, string Kind, string Category, string Url, int Weight, bool Enabled,
        bool RequireAiKeywords, DateTime? LastRunAt, string? LastStatus, string? LastError, int LastItemCount, int ConsecutiveFailures);
    public sealed record SourcesBody(List<SourceBody> Sources, bool CanEdit);
    public sealed record StartBody(List<ShiftBody> Shifts, List<string> Errors);

    [Fact]
    public async Task Manual_shift_stores_news_skips_the_broken_feed_and_merges_duplicates()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var res = await owner.PostAsync($"/api/workspaces/{DemoSeeder.KoduLabs}/shifts", null);
        res.EnsureSuccessStatusCode();
        var shift = (await res.Content.ReadFromJsonAsync<ShiftBody>())!;

        // The broken feed failed on its own; the shift still finished.
        Assert.Equal("Partial", shift.Status);
        Assert.NotNull(shift.FinishedAt);
        Assert.Equal(1, shift.SourcesFailed);
        var verge = Assert.Single(shift.Sources, s => s.Status == "failed");
        Assert.Equal("The Verge AI", verge.Name);
        Assert.Contains("500", verge.Error);
        // No Gemini key in tests: grounded search is skipped, not failed.
        Assert.Equal("skipped", Assert.Single(shift.Sources, s => s.Kind == "GroundedSearch").Status);
        Assert.True(shift.ItemsNew >= 25, $"expected 25+ new items, got {shift.ItemsNew}");
        Assert.True(shift.Filtered.GetValueOrDefault("TooOld") > 0);
        Assert.True(shift.Filtered.GetValueOrDefault("Sponsored") > 0);
        Assert.True(shift.Filtered.GetValueOrDefault("NotAi") > 0);

        var news = (await owner.GetFromJsonAsync<List<NewsBody>>($"/api/workspaces/{DemoSeeder.KoduLabs}/news"))!;
        Assert.Equal(shift.ItemsNew, news.Count);
        // No duplicate links, no old or sponsored stories.
        Assert.Equal(news.Count, news.Select(n => UrlCanonicalizer.Canonicalize(n.Url)).Distinct().Count());
        Assert.DoesNotContain(news, n => n.Title.Contains("last week", StringComparison.Ordinal));
        Assert.DoesNotContain(news, n => n.Title.StartsWith("Sponsored", StringComparison.Ordinal));
        // A real new project is news; a nearly empty copy of a known one isn't.
        Assert.Contains(news, n => n.Url.Contains("-kit", StringComparison.Ordinal));
        Assert.DoesNotContain(news, n => n.Url.Contains("copycat", StringComparison.Ordinal));
        Assert.All(news, n => Assert.True(n.PublishedAt > DateTime.UtcNow.AddHours(-49)));
        // One story from OpenAI, TechCrunch (same title) and Hacker News (same link): one item, three sources.
        var nova = Assert.Single(news, n => n.Title.Contains("GPT-9 Nova", StringComparison.Ordinal));
        Assert.Equal(FakeNewsWeb.SharedStory, nova.Title);
        Assert.Equal(new[] { "OpenAI News", "TechCrunch AI", "Hacker News (AI)" }, nova.Sources);
        Assert.Equal(5, nova.MaxSourceWeight);

        // A second run finds the same stories again: nothing new, all merged.
        var again = (await (await owner.PostAsync($"/api/workspaces/{DemoSeeder.KoduLabs}/shifts", null)).Content.ReadFromJsonAsync<ShiftBody>())!;
        Assert.Equal(0, again.ItemsNew);
        Assert.True(again.ItemsMerged >= shift.ItemsNew);
        Assert.Equal(news.Count, (await owner.GetFromJsonAsync<List<NewsBody>>($"/api/workspaces/{DemoSeeder.KoduLabs}/news"))!.Count);

        // The source list remembers the failure.
        var sources = (await owner.GetFromJsonAsync<SourcesBody>($"/api/workspaces/{DemoSeeder.KoduLabs}/sources"))!;
        var vergeSource = Assert.Single(sources.Sources, s => s.Name == "The Verge AI");
        Assert.Equal("failed", vergeSource.LastStatus);
        Assert.Equal(2, vergeSource.ConsecutiveFailures);
        Assert.Equal("ok", Assert.Single(sources.Sources, s => s.Name == "OpenAI News").LastStatus);

        var history = (await owner.GetFromJsonAsync<List<ShiftBody>>($"/api/workspaces/{DemoSeeder.KoduLabs}/shifts"))!;
        Assert.Equal(again.Id, history[0].Id);
    }

    [Fact]
    public async Task Banned_topics_keep_matching_news_out()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var url = $"/api/workspaces/{DemoSeeder.NarasimhaSn}/brand-profile";
        var profile = (await owner.GetFromJsonAsync<WorkspaceTests.ProfileBody>(url))!;
        (await owner.PutAsJsonAsync(url, new
        {
            profile.Voice, profile.Audience, profile.ToneFormal, profile.ToneTechnical, profile.ToneOpinion,
            profile.BannedWords, profile.DefaultHashtags, profile.Languages, bannedTopics = new[] { FakeNewsWeb.BannedWord },
        })).EnsureSuccessStatusCode();

        // Other tests may have run a shift here before the topic was banned; this shift must add no banned news.
        var newsUrl = $"/api/workspaces/{DemoSeeder.NarasimhaSn}/news";
        static int Banned(List<NewsBody> list) => list.Count(n => n.Title.Contains(FakeNewsWeb.BannedWord, StringComparison.OrdinalIgnoreCase));
        var before = Banned((await owner.GetFromJsonAsync<List<NewsBody>>(newsUrl))!);
        var shift = (await (await owner.PostAsync($"/api/workspaces/{DemoSeeder.NarasimhaSn}/shifts", null)).Content.ReadFromJsonAsync<ShiftBody>())!;
        Assert.True(shift.Filtered.GetValueOrDefault("BannedTopic") > 0);
        var news = (await owner.GetFromJsonAsync<List<NewsBody>>(newsUrl))!;
        Assert.NotEmpty(news);
        Assert.Equal(before, Banned(news));
    }

    [Fact]
    public async Task Only_the_owner_can_start_a_shift()
    {
        var demo = await factory.SignedInClientAsync(DemoSeeder.DemoEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.PostAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/shifts", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await demo.PostAsync($"/api/workspaces/{DemoSeeder.NarasimhaSn}/shifts", null)).StatusCode);
        // Viewers can still read the news and the source list.
        Assert.Equal(HttpStatusCode.OK, (await demo.GetAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/news")).StatusCode);
        Assert.False((await demo.GetFromJsonAsync<SourcesBody>($"/api/workspaces/{DemoSeeder.Dhruvika}/sources"))!.CanEdit);
    }

    [Fact]
    public async Task Scheduled_start_needs_the_echo_key()
    {
        var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/shifts/start", null)).StatusCode);

        var wrong = new HttpRequestMessage(HttpMethod.Post, "/api/shifts/start");
        wrong.Headers.Add("X-Echo-Key", "not-the-key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(wrong)).StatusCode);

        var right = new HttpRequestMessage(HttpMethod.Post, $"/api/shifts/start?workspace={DemoSeeder.Dhruvika}");
        right.Headers.Add("X-Echo-Key", ApiFactory.ShiftKey);
        var res = await anonymous.SendAsync(right);
        res.EnsureSuccessStatusCode();
        var body = (await res.Content.ReadFromJsonAsync<StartBody>())!;
        var shift = Assert.Single(body.Shifts);
        Assert.Equal(DemoSeeder.Dhruvika, shift.Workspace);
        Assert.Equal("Schedule", shift.Trigger);
        Assert.Equal("n8n", shift.StartedBy);
    }

    [Fact]
    public async Task The_morning_run_is_one_at_a_time_and_the_backup_runs_only_what_was_missed()
    {
        var morning = factory.Services.GetRequiredService<SignalDesk.Api.Content.MorningRun>();
        async Task<List<(string Slug, Guid Id, int Runs)>> CountAsync()
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            var day = DateTime.UtcNow.Date;
            return [.. (await db.Workspaces.Where(w => w.Slug == DemoSeeder.Dhruvika || w.Slug == DemoSeeder.NarasimhaSn)
                .Select(w => new { w.Slug, w.Id, Runs = db.Shifts.Count(s => s.WorkspaceId == w.Id && s.Trigger == ShiftTrigger.Schedule && s.StartedAt >= day) }).ToListAsync())
                .Select(x => (x.Slug, x.Id, x.Runs))];
        }
        var before = await CountAsync();
        var demo = before.Single(w => w.Slug == DemoSeeder.Dhruvika);
        var real = before.Single(w => w.Slug == DemoSeeder.NarasimhaSn);

        // A second call while it runs (n8n's retry) joins the first; the real workspace goes first.
        var first = morning.Start([demo.Id, real.Id], "n8n");
        Assert.True(morning.IsRunning);
        Assert.Same(first, morning.Start([demo.Id], "n8n"));
        Assert.Equal([DemoSeeder.NarasimhaSn, DemoSeeder.Dhruvika], (await first).Shifts.Select(s => s.Workspace));
        Assert.False(morning.IsRunning);

        // One workspace was cut off half-way: the backup runs that one, and only once. Until then its history can still be read.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            var day = DateTime.UtcNow.Date;
            await db.Shifts.Where(s => s.WorkspaceId == real.Id && s.StartedAt >= day).ExecuteUpdateAsync(x => x.SetProperty(s => s.Trigger, ShiftTrigger.Manual));
            db.Shifts.Add(new Shift { WorkspaceId = real.Id, Trigger = ShiftTrigger.Schedule, StartedBy = "n8n", StartedAt = day.AddMinutes(-1) > DateTime.UtcNow.AddMinutes(-16) ? day : DateTime.UtcNow.AddMinutes(-16) });
            await db.SaveChangesAsync();
        }
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        Assert.DoesNotContain("\"sources\":null", await owner.GetStringAsync($"/api/workspaces/{DemoSeeder.NarasimhaSn}/shifts?take=5"));
        var options = Microsoft.Extensions.Options.Options.Create(new RadarOptions { TimerEnabled = true, TimeZone = "UTC", DailyAt = DateTime.UtcNow.AddMinutes(-1).ToString("HH:mm") });
        var timer = new SignalDesk.Api.Content.ShiftTimer(factory.Services.GetRequiredService<IServiceScopeFactory>(), options, TimeProvider.System, morning,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SignalDesk.Api.Content.ShiftTimer>.Instance);
        await timer.TickAsync(CancellationToken.None);
        await timer.TickAsync(CancellationToken.None);
        var after = await CountAsync();
        Assert.Equal(2, after.Single(w => w.Id == real.Id).Runs);   // the one that was cut off and the backup
        Assert.Equal(demo.Runs + 1, after.Single(w => w.Id == demo.Id).Runs);
    }

    // 31 Dec 2026: the search found a page again that had been dated back to its real day, outside the days the duplicate check looked at.
    // The address is unique, so saving the whole shift failed.
    [Fact]
    public async Task A_page_found_again_long_after_its_date_does_not_stop_the_shift()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        (await owner.PostAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/shifts", null)).EnsureSuccessStatusCode();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        var news = db.NewsItems.Where(n => db.Workspaces.Any(w => w.Id == n.WorkspaceId && w.Slug == DemoSeeder.Dhruvika));
        var before = await news.CountAsync();
        Assert.True(before > 0);
        var dates = await news.ToDictionaryAsync(n => n.Id, n => n.PublishedAt);
        await news.ExecuteUpdateAsync(x => x.SetProperty(n => n.PublishedAt, DateTime.UtcNow.AddDays(-20)));
        try
        {
            var again = await owner.PostAsync($"/api/workspaces/{DemoSeeder.Dhruvika}/shifts", null);
            Assert.True(again.IsSuccessStatusCode, await again.Content.ReadAsStringAsync());
            Assert.True((await again.Content.ReadFromJsonAsync<ShiftBody>())!.ItemsMerged >= before);
        }
        finally { foreach (var (id, at) in dates) await db.NewsItems.Where(n => n.Id == id).ExecuteUpdateAsync(x => x.SetProperty(n => n.PublishedAt, at)); }
    }

    /// <summary>Fails the next saves that would store a shift's result.</summary>
    private sealed class BadSaves : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public int Left { get; set; }
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData data,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (Left > 0 && data.Context!.ChangeTracker.Entries<Shift>().Any(e => e.State == EntityState.Modified))
            {
                Left--;
                throw new DbUpdateException("See the inner exception.", new InvalidOperationException("the real reason"));
            }
            return base.SavingChangesAsync(data, result, ct);
        }
    }

    [Fact]
    public async Task A_shift_that_cannot_be_saved_is_tried_again_at_once_and_later_by_the_backup()
    {
        var bad = new BadSaves();
        using var app = factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.ConfigureDbContext<SignalDeskDbContext>(o => o.AddInterceptors(bad))));
        var morning = app.Services.GetRequiredService<SignalDesk.Api.Content.MorningRun>();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        var ws = await db.Workspaces.Where(w => w.Slug == DemoSeeder.Dhruvika).Select(w => w.Id).SingleAsync();
        var mine = db.Shifts.AsNoTracking().Where(s => s.WorkspaceId == ws && s.Trigger == ShiftTrigger.Schedule);
        await mine.ExecuteUpdateAsync(x => x.SetProperty(s => s.Trigger, ShiftTrigger.Manual));
        Task<List<ShiftStatus>> States() => mine.OrderBy(s => s.StartedAt).Select(s => s.Status).ToListAsync();

        // One bad save: the second try delivers, and nothing stays "running".
        bad.Left = 1;
        var once = await morning.Start([ws], "n8n");
        Assert.Empty(once.Errors);
        Assert.Single(once.Shifts);
        var states = await States();
        Assert.Equal(2, states.Count);
        Assert.Equal(ShiftStatus.Failed, states[0]);
        Assert.DoesNotContain(states[1], new[] { ShiftStatus.Failed, ShiftStatus.Running });

        // Both tries fail: the real reason is reported, the backup waits ten minutes and then runs it.
        await mine.ExecuteUpdateAsync(x => x.SetProperty(s => s.Trigger, ShiftTrigger.Manual));
        bad.Left = 2;
        Assert.Contains("the real reason", Assert.Single((await morning.Start([ws], "n8n")).Errors));
        await db.Workspaces.Where(w => w.Id != ws && w.NewsShift).ExecuteUpdateAsync(x => x.SetProperty(w => w.PausedAt, DateTime.UtcNow));
        try
        {
            var options = Microsoft.Extensions.Options.Options.Create(new RadarOptions { TimerEnabled = true, TimeZone = "UTC", DailyAt = DateTime.UtcNow.AddMinutes(-1).ToString("HH:mm") });
            var timer = new SignalDesk.Api.Content.ShiftTimer(app.Services.GetRequiredService<IServiceScopeFactory>(), options, TimeProvider.System, morning,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SignalDesk.Api.Content.ShiftTimer>.Instance);
            await timer.TickAsync(CancellationToken.None);
            Assert.Equal([ShiftStatus.Failed, ShiftStatus.Failed], await States());
            var earlier = DateTime.UtcNow.AddMinutes(-11);
            await mine.ExecuteUpdateAsync(x => x.SetProperty(s => s.StartedAt, earlier));
            if (earlier.Date != DateTime.UtcNow.Date) return;   // just after midnight UTC the earlier tries belong to yesterday
            await timer.TickAsync(CancellationToken.None);
            await timer.TickAsync(CancellationToken.None);
            Assert.Equal(3, (await States()).Count);
        }
        finally { await db.Workspaces.Where(w => w.Id != ws).ExecuteUpdateAsync(x => x.SetProperty(w => w.PausedAt, (DateTime?)null)); }
    }

    [Fact]
    public void News_text_is_kept_storable()
    {
        Assert.Equal("ab", NewsDeduper.Storable("a\0b"));
        Assert.Equal("ok 🎬", NewsDeduper.Storable("ok 🎬"));
        Assert.Equal("cut ", NewsDeduper.Storable("cut 🎬"[..5]));   // a cut through the middle of an emoji
    }

    [Fact]
    public async Task Owner_adds_edits_and_deletes_a_source()
    {
        var owner = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var url = $"/api/workspaces/{DemoSeeder.Dhruvika}/sources";
        var list = (await owner.GetFromJsonAsync<SourcesBody>(url))!;
        Assert.True(list.CanEdit);
        Assert.Contains(list.Sources, s => s.Kind == "HackerNews");
        Assert.Contains(list.Sources, s => s.Kind == "GroundedSearch");

        var bad = await owner.PostAsJsonAsync(url, new { name = "Bad", url = "not a link", weight = 9 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var added = await owner.PostAsJsonAsync(url, new { name = "Mistral news", url = "https://mistral.ai/news/rss", category = "Vendor", weight = 4 });
        added.EnsureSuccessStatusCode();
        var source = (await added.Content.ReadFromJsonAsync<SourceBody>())!;
        Assert.Equal("Rss", source.Kind);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(url, new { name = "Mistral news", url = "https://mistral.ai/x" })).StatusCode);

        var changed = (await (await owner.PutAsJsonAsync($"{url}/{source.Id}", new { enabled = false, weight = 2 })).Content.ReadFromJsonAsync<SourceBody>())!;
        Assert.False(changed.Enabled);
        Assert.Equal(2, changed.Weight);
        Assert.Equal("https://mistral.ai/news/rss", changed.Url);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{url}/{source.Id}")).StatusCode);
        Assert.DoesNotContain((await owner.GetFromJsonAsync<SourcesBody>(url))!.Sources, s => s.Id == source.Id);

        var editor = await factory.SignedInClientAsync(DemoSeeder.EditorEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsJsonAsync(url, new { name = "X", url = "https://x.test/feed" })).StatusCode);
    }
}
