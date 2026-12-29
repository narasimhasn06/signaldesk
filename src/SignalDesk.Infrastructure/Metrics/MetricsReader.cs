using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Metrics;

public sealed record MetricsRun(int Posts, IReadOnlyList<string> Notes);

/// <summary>
/// Day 12: reads how the posts are doing. Every morning at 08:00 the numbers of the last 30 days' posts and the followers; every
/// half hour only whether a private Short has gone public. LinkedIn gives personal profiles' numbers to approved partners only, so
/// the owner types those in.
/// </summary>
public sealed class MetricsReader(SignalDeskDbContext db, YouTubeConnector youTube, YouTubeClient youTubeApi, InstagramConnector instagram,
    InstagramClient instagramApi, IActivityLogger activity, TimeProvider clock, ILogger<MetricsReader> log, PinnedComment pinned, Telegram.TelegramClient telegram)
{
    public static readonly TimeOnly DailyAt = new(8, 0);
    public const int Days = 30;
    public static readonly TimeSpan PrivateCheck = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan StillPrivateAfter = TimeSpan.FromMinutes(15);
    public const string InsightsNote = "Instagram views, reach, shares and saves are missing: SignalDesk's Instagram access was made without the permission instagram_manage_insights.";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Whatever is due now, for every real workspace. A fault never stops the caller's other work.</summary>
    public async Task RunDueAsync(CancellationToken ct)
    {
        foreach (var w in await db.Workspaces.AsNoTracking().Where(w => w.Kind == WorkspaceKind.Real).ToListAsync(ct))
        {
            try
            {
                var today = DateOnly.FromDateTime(LocalTime.ToLocal(Now, w.Timezone));
                var due = LocalTime.ToUtc(today, DailyAt, w.Timezone);
                var last = await db.MetricsStates.Where(s => s.WorkspaceId == w.Id).Select(s => (DateTime?)s.LastReadAt).SingleOrDefaultAsync(ct);
                if (Now >= due && (last is null || last < due)) await ReadAsync(w, "echo", null, ct);
                else await SeePrivateShortsAsync(w, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                db.ChangeTracker.Clear();
                log.LogWarning("Metrics for {Workspace} not read: {Message}", w.Slug, ex.Message);
            }
        }
    }

    /// <summary>Asks YouTube whether Shorts that were private have gone public since (scheduled in YouTube Studio, for example).</summary>
    private async Task SeePrivateShortsAsync(Workspace w, CancellationToken ct)
    {
        var (since, checkedBefore) = (Now.AddDays(-14), Now - PrivateCheck);
        var rows = await db.Publications.Where(p => p.WorkspaceId == w.Id && p.Channel == ContentChannel.YouTube && p.Succeeded && p.ExternalId != null
            && p.PublicAt == null && (p.CreatedAt >= since || p.ScheduledAt >= since) && (p.CheckedAt == null || p.CheckedAt < checkedBefore)).ToListAsync(ct);
        if (rows.Count == 0) return;
        foreach (var r in rows) r.CheckedAt = Now;   // also when it fails: the next try is in half an hour, not in a minute
        await db.SaveChangesAsync(ct);
        var (_, token) = await youTube.AccessAsync(w.Id, ct);
        var seen = (await youTubeApi.GetNumbersAsync(token, [.. rows.Select(r => r.ExternalId!).Distinct()], ct)).ToLookup(v => v.Id);
        foreach (var r in rows)
            if (seen[r.ExternalId!].FirstOrDefault() is { } v) r.SeeOnYouTube(v.Privacy, v.PublishAt, v.PublishedAt, Now);
        await db.SaveChangesAsync(ct);
        foreach (var r in rows.Where(r => r.PublicAt is not null)) await pinned.SendAsync(r, ct);
        foreach (var r in rows.Where(r => r.PublicAt is null && seen[r.ExternalId!].Any())) await TellStillPrivateAsync(w, r, ct);
    }

    /// <summary>A video that should be public by now and isn't: YouTube says nothing about that by itself, so Echo does, once.</summary>
    private async Task TellStillPrivateAsync(Workspace w, Publication p, CancellationToken ct)
    {
        if (p.StillPrivateToldAt is not null || p.Privacy != "private" || !telegram.IsConfigured) return;
        var due = p.ScheduledAt ?? (await db.ScheduledPosts.AnyAsync(s => s.PublicationId == p.Id && s.Privacy == "public", ct) ? p.CreatedAt : null);
        // A quarter of an hour of patience; and nothing about old videos, which the owner may have made private on purpose.
        if (due is not { } at || at > Now - StillPrivateAfter || at < Now.AddDays(-2)) return;
        var title = p.PackId is { } pack ? await db.ContentPacks.Where(x => x.Id == pack).Join(db.Topics, x => x.TopicId, t => t.Id, (_, t) => t.Title).FirstOrDefaultAsync(ct)
            : await db.Uploads.Where(u => u.Id == p.UploadId).Select(u => u.Title).FirstOrDefaultAsync(ct);
        static string E(string x) => System.Net.WebUtility.HtmlEncode(x);
        try
        {
            await telegram.SendMessageAsync(telegram.OwnerChatId, $"⚠️ <b>Still private on YouTube</b> · {E(w.Name)}\n<i>{E(title ?? "")}</i>\n"
                + $"It should be public since {E(Telegram.TopicCards.WhenText(at, w.Timezone))}. Open it in YouTube Studio, look for a restriction, and set Visibility to Public:\n{E(Core.Content.YouTubeRules.StudioUrl(p.ExternalId!))}", null, ct);
            p.StillPrivateToldAt = Now;
            await db.SaveChangesAsync(ct);
        }
        catch (HttpRequestException ex) { log.LogWarning("Still-private note not sent: {Message}", ex.Message); }
    }

    /// <summary>YouTube's developer policies: stored numbers go when the video does, also for posts too old for new readings.</summary>
    private async Task ForgetDeletedAsync(Guid workspaceId, string token, CancellationToken ct)
    {
        var kept = await db.Publications.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && p.Channel == ContentChannel.YouTube && p.ExternalId != null
            && db.MetricReadings.Any(m => m.PublicationId == p.Id)).Select(p => new { p.Id, p.ExternalId }).ToListAsync(ct);
        if (kept.Count == 0) return;
        var there = (await youTubeApi.GetNumbersAsync(token, [.. kept.Select(p => p.ExternalId!).Distinct()], ct)).Select(v => v.Id).ToHashSet();
        var gone = kept.Where(p => !there.Contains(p.ExternalId!)).Select(p => p.Id).ToList();
        if (gone.Count > 0) await db.MetricReadings.Where(m => gone.Contains(m.PublicationId)).ExecuteDeleteAsync(ct);
    }

    /// <summary>YouTube's developer policies: 30 days without a working permission (removed at Google, or never renewed) and the numbers go.</summary>
    private async Task ForgetWithoutPermissionAsync(Guid workspaceId, DateTime now, CancellationToken ct)
    {
        var last = new[]
        {
            await db.FollowerReadings.Where(f => f.WorkspaceId == workspaceId && f.Channel == ContentChannel.YouTube).MaxAsync(f => (DateTime?)f.ReadAt, ct),
            await db.MetricReadings.Where(m => m.WorkspaceId == workspaceId && db.Publications.Any(p => p.Id == m.PublicationId && p.Channel == ContentChannel.YouTube))
                .MaxAsync(m => (DateTime?)m.ReadAt, ct),
        }.Max();
        if (last < now.AddDays(-Days)) await youTube.ForgetNumbersAsync(workspaceId, ct);
    }

    public async Task<MetricsRun> ReadAsync(Workspace w, string by, string? requestId, CancellationToken ct)
    {
        var now = Now;
        var since = now.AddDays(-Days);
        var pubs = await db.Publications.Where(p => p.WorkspaceId == w.Id && p.Succeeded && p.ExternalId != null && p.CreatedAt >= since).ToListAsync(ct);
        var channels = await db.ChannelConnections.AsNoTracking().Where(c => c.WorkspaceId == w.Id).Select(c => c.Channel).ToListAsync(ct);
        var notes = new List<string>();
        var read = 0;
        var nowPublic = new List<Publication>();
        var youTubeRead = false;

        if (channels.Contains(YouTubeConnector.Channel))
            await TryAsync("YouTube", async () =>
            {
                var (_, token) = await youTube.AccessAsync(w.Id, ct);
                await ForgetDeletedAsync(w.Id, token, ct);
                var mine = pubs.Where(p => p.Channel == ContentChannel.YouTube).ToList();
                if (mine.Count > 0)
                {
                    var seen = (await youTubeApi.GetNumbersAsync(token, [.. mine.Select(p => p.ExternalId!).Distinct()], ct)).ToLookup(v => v.Id);
                    foreach (var p in mine)
                    {
                        p.CheckedAt = now;
                        if (seen[p.ExternalId!].FirstOrDefault() is not { } v) continue;
                        var wasPublic = p.PublicAt is not null;
                        p.SeeOnYouTube(v.Privacy, v.PublishAt, v.PublishedAt, now);
                        if (!wasPublic && p.PublicAt is not null) nowPublic.Add(p);
                        if (p.PublicAt is null) continue;
                        Add(p, new MetricReading { Views = v.Views, Likes = v.Likes, Comments = v.Comments });
                    }
                }
                Followers(ContentChannel.YouTube, await youTubeApi.SubscribersAsync(token, ct));
                youTubeRead = true;
            });
        if (!youTubeRead) await ForgetWithoutPermissionAsync(w.Id, now, ct);

        if (channels.Contains(InstagramConnector.Channel))
            await TryAsync("Instagram", async () =>
            {
                var (account, token) = await instagram.AccessAsync(w.Id, ct);
                var insights = true;
                foreach (var p in pubs.Where(p => p.Channel == ContentChannel.Instagram))
                {
                    try
                    {
                        var (likes, comments) = await instagramApi.CountsAsync(token, p.ExternalId!, ct);
                        IReadOnlyDictionary<string, long> more = new Dictionary<string, long>();
                        if (insights)
                        {
                            try { more = await instagramApi.InsightsAsync(token, p.ExternalId!, ct); }
                            catch (InstagramPermissionException) { insights = false; notes.Add(InsightsNote); }
                        }
                        Add(p, new MetricReading { Likes = likes, Comments = comments, Views = Get(more, "views"), Reach = Get(more, "reach"), Shares = Get(more, "shares"), Saves = Get(more, "saved") });
                    }
                    catch (HttpRequestException ex) when (ex is not InstagramAuthException && ex.StatusCode is { } c && (int)c is >= 400 and < 500 and not 429)
                    {
                        notes.Add($"One Instagram Reel can't be read (deleted?): {p.Url}");
                    }
                }
                Followers(ContentChannel.Instagram, await instagramApi.FollowersAsync(token, account.AccountId, ct));
            });

        var state = await db.MetricsStates.SingleOrDefaultAsync(s => s.WorkspaceId == w.Id, ct);
        if (state is null) db.MetricsStates.Add(state = new MetricsState { WorkspaceId = w.Id });
        (state.LastReadAt, state.Notes) = (now, notes);
        await db.SaveChangesAsync(ct);
        foreach (var p in nowPublic) await pinned.SendAsync(p, ct);
        if (read > 0) await activity.LogAsync(w.Id, by, ActivityActions.MetricsRead, new { posts = read, notes }, requestId, ct);
        return new MetricsRun(read, notes);

        static long? Get(IReadOnlyDictionary<string, long> d, string k) => d.TryGetValue(k, out var n) ? n : null;

        void Add(Publication p, MetricReading m)
        {
            (m.WorkspaceId, m.PublicationId, m.ReadAt) = (w.Id, p.Id, now);
            db.MetricReadings.Add(m);
            read++;
        }

        void Followers(ContentChannel c, long? n)
        {
            if (n is { } count) db.FollowerReadings.Add(new FollowerReading { WorkspaceId = w.Id, Channel = c, ReadAt = now, Followers = count });
        }

        async Task TryAsync(string name, Func<Task> work)
        {
            try { await work(); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                log.LogWarning("{Channel} numbers for {Workspace} not read: {Message}", name, w.Slug, ex.Message);
                notes.Add($"{name} could not be read: {(ex is TaskCanceledException ? "it did not answer in time." : ex.Message)}");
            }
        }
    }
}
