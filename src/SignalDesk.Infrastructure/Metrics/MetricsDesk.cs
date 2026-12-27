using Microsoft.EntityFrameworkCore;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Infrastructure.Echo;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Metrics;

/// <summary>PackId is null for the owner's own videos.</summary>
public sealed record PostNumbers(Guid Id, Guid? PackId, string Title, string Channel, string? Url, DateTime LiveAt, long? Views, long? Reach, long? Likes, long? Comments,
    long? Shares, long? Saves, double? Engagement, DateTime? ReadAt, bool ByHand);
public sealed record DayViews(DateOnly Day, long Views);
public sealed record ChannelNumbers(string Channel, int Posts, int Measured, long Views, long? Likes, long? Comments, double? Engagement, long? Followers, long? FollowerChange,
    IReadOnlyList<DayViews> Trend);
public sealed record MetricsOverview(int Days, IReadOnlyList<ChannelNumbers> Channels, IReadOnlyList<PostNumbers> Posts, long Views, decimal Usd, decimal? UsdPerThousandViews);

/// <summary>Day 12: the numbers for the Metrics page and the weekly report. Numbers a channel didn't give stay empty.</summary>
public sealed class MetricsDesk(SignalDeskDbContext db, EchoDesk desk, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static readonly ContentChannel[] Channels = [ContentChannel.LinkedIn, ContentChannel.YouTube, ContentChannel.Instagram];

    /// <summary>
    /// YouTube's developer policies (III.E.4.h) don't let an app make new figures out of YouTube's numbers. They are shown as YouTube
    /// gives them and stay out of the engagement rate, the totals across channels, the cost per view and the topic scoring.
    /// </summary>
    public static bool MayCalculate(string channel) => channel != "YouTube";

    /// <summary>A cost per 1,000 views from a handful of views says nothing.</summary>
    public const int MinViewsForCost = 100;

    /// <summary>Reactions of any kind per view. Null without views: a rate of nothing says nothing.</summary>
    public static double? Rate(long? views, params long?[] actions) =>
        views is > 0 && actions.Any(a => a is not null) ? Math.Round(actions.Sum(a => a ?? 0) / (double)views.Value, 4) : null;

    public async Task<MetricsOverview> OverviewAsync(Workspace w, int days, CancellationToken ct)
    {
        var now = Now;
        var today = DateOnly.FromDateTime(LocalTime.ToLocal(now, w.Timezone));
        var first = today.AddDays(1 - days);
        var (from, to) = LocalTime.Range(first, days, w.Timezone);
        var posts = await PostsAsync(w, from, to, ct);
        var ids = posts.Select(p => p.Id).ToList();
        var readings = (await db.MetricReadings.AsNoTracking().Where(m => ids.Contains(m.PublicationId) && m.Views != null).Select(m => new { m.PublicationId, m.ReadAt, m.Views }).ToListAsync(ct))
            .Select(m => (m.PublicationId, Day: DateOnly.FromDateTime(LocalTime.ToLocal(m.ReadAt, w.Timezone)), m.ReadAt, Views: m.Views!.Value)).ToList();
        var followers = await db.FollowerReadings.AsNoTracking().Where(f => f.WorkspaceId == w.Id && f.ReadAt >= from && f.ReadAt < to).OrderBy(f => f.ReadAt).ToListAsync(ct);

        var channels = new List<ChannelNumbers>();
        foreach (var c in Channels)
        {
            var name = EchoDesk.Channel(c);
            var mine = posts.Where(p => p.Channel == name).ToList();
            var fans = followers.Where(f => f.Channel == c).ToList();
            if (mine.Count == 0 && fans.Count == 0) continue;
            var measured = mine.Where(p => p.Views is not null).ToList();
            var byPost = readings.Where(r => mine.Any(p => p.Id == r.PublicationId)).GroupBy(r => r.PublicationId).ToList();
            // All views so far, day by day: each post counts with its latest reading up to that day.
            var trend = byPost.SelectMany(g => g).Select(r => r.Day).Distinct().Order()
                .Select(d => new DayViews(d, byPost.Sum(g => g.Where(r => r.Day <= d).OrderBy(r => r.ReadAt).Select(r => r.Views).LastOrDefault()))).ToList();
            long? latest = fans.Count == 0 ? null : fans[^1].Followers;
            long? change = fans.Count < 2 || !MayCalculate(name) ? null : fans[^1].Followers - fans[0].Followers;
            channels.Add(new(name, mine.Count, measured.Count, measured.Sum(p => p.Views!.Value), Sum(mine.Select(p => p.Likes)), Sum(mine.Select(p => p.Comments)),
                !MayCalculate(name) ? null : Rate(measured.Sum(p => p.Views), measured.Sum(p => p.Likes ?? 0), measured.Sum(p => p.Comments ?? 0), measured.Sum(p => p.Shares ?? 0), measured.Sum(p => p.Saves ?? 0)),
                latest, change, trend));
        }
        var views = channels.Where(c => MayCalculate(c.Channel)).Sum(c => c.Views);
        var usd = await db.CostEntries.Where(c => c.WorkspaceId == w.Id && c.CreatedAt >= from && c.CreatedAt < to).SumAsync(c => c.EstimatedUsd, ct);
        return new(days, channels, [.. posts.OrderByDescending(p => p.Views ?? -1).ThenByDescending(p => p.LiveAt)], views, usd, views < MinViewsForCost ? null : Math.Round(usd / views * 1000, 2));

        // Nothing read is no number, not a zero.
        static long? Sum(IEnumerable<long?> n) => n.Any(x => x is not null) ? n.Sum(x => x ?? 0) : null;
    }

    /// <summary>The posts that went live in a period, each with its latest numbers.</summary>
    public async Task<List<PostNumbers>> PostsAsync(Workspace w, DateTime start, DateTime end, CancellationToken ct)
    {
        var rows = await (from p in desk.Live(w.Id, start, end)
                          join k in db.ContentPacks.AsNoTracking() on p.PackId equals k.Id
                          join t in db.Topics.AsNoTracking() on k.TopicId equals t.Id
                          select new { p.Id, p.PackId, p.Channel, p.Url, LiveAt = p.PublicAt ?? p.CreatedAt, t.Title }).ToListAsync(ct);
        rows.AddRange(await (from p in desk.Live(w.Id, start, end)
                             join u in db.Uploads.AsNoTracking() on p.UploadId equals u.Id
                             select new { p.Id, p.PackId, p.Channel, p.Url, LiveAt = p.PublicAt ?? p.CreatedAt, Title = u.Title != "" ? u.Title : u.FileName }).ToListAsync(ct));
        var ids = rows.Select(r => r.Id).ToList();
        var latest = (await db.MetricReadings.AsNoTracking().Where(m => ids.Contains(m.PublicationId)).ToListAsync(ct)).GroupBy(m => m.PublicationId).ToDictionary(g => g.Key, g => g.MaxBy(m => m.ReadAt)!);
        return rows.Select(r =>
        {
            var m = latest.GetValueOrDefault(r.Id);
            return new PostNumbers(r.Id, r.PackId, r.Title, EchoDesk.Channel(r.Channel), r.Url, r.LiveAt, m?.Views, m?.Reach, m?.Likes, m?.Comments, m?.Shares, m?.Saves,
                r.Channel == ContentChannel.YouTube ? null : Rate(m?.Views, m?.Likes, m?.Comments, m?.Shares, m?.Saves), m?.ReadAt, m is not null && m.By != "echo");
        }).ToList();
    }
}
