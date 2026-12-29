using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Echo;

public sealed record TimesheetLine(string Task, string Title, Guid? PackId, DateTime StartedAt, DateTime FinishedAt, double Minutes, bool Succeeded, int AiCalls,
    long Credits, decimal Usd);
public sealed record TimesheetTotal(string Task, int Count, double Minutes, long Credits, decimal Usd);
public sealed record Timesheet(DateOnly Week, IReadOnlyList<TimesheetLine> Lines, IReadOnlyList<TimesheetTotal> Totals, double Minutes, long Credits, decimal Usd,
    int PublishedStories, decimal? UsdPerStory);

public sealed record EchoKpis(int Days, IReadOnlyDictionary<string, int> Published, int Packs, int ReadyUntouched, double? MedianApprovalMinutes, decimal? UsdPerStory);

public sealed record ShiftLogEntry(DateTime At, string Who, string Text, Guid? PackId, bool Problem);

/// <summary>Day 11: what Echo did, what it cost and what is waiting for the owner, read from the tables the other days fill.</summary>
public sealed class EchoDesk(SignalDeskDbContext db, IActivityLogger activity, SchedulerSignal scheduler, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public static string Channel(ContentChannel c) => c switch { ContentChannel.LinkedIn => "LinkedIn", ContentChannel.YouTube => "YouTube", ContentChannel.Instagram => "Instagram", _ => "Short script" };

    public DateOnly Today(Workspace w) => DateOnly.FromDateTime(LocalTime.ToLocal(Now, w.Timezone));

    /// <summary>The stored settings, or the defaults (not tracked) when the owner never saved any.</summary>
    public async Task<EchoSettings> SettingsAsync(Guid workspaceId, CancellationToken ct) =>
        await db.EchoSettings.AsNoTracking().SingleOrDefaultAsync(s => s.WorkspaceId == workspaceId, ct) ?? new EchoSettings { WorkspaceId = workspaceId };

    // --- Pause -----------------------------------------------------------------------------------------------------

    /// <summary>Scheduled posts that wait because of the pause: their time has passed.</summary>
    public Task<int> HeldAsync(Guid workspaceId, CancellationToken ct)
    {
        var now = Now;
        return db.ScheduledPosts.CountAsync(s => s.WorkspaceId == workspaceId && s.Status == ScheduleStatus.Scheduled && s.DueAt <= now, ct);
    }

    public async Task<bool> PauseAsync(Workspace w, string actor, string? requestId, CancellationToken ct)
    {
        var now = Now;
        var changed = await db.Workspaces.Where(x => x.Id == w.Id && x.PausedAt == null).ExecuteUpdateAsync(u => u.SetProperty(x => x.PausedAt, now), ct);
        if (changed == 0) return false;
        await activity.LogAsync(w.Id, actor, ActivityActions.EchoPaused, null, requestId, ct);
        return true;
    }

    /// <summary>Resumes and returns how many held posts now go out, or null when Echo wasn't paused.</summary>
    public async Task<int?> ResumeAsync(Workspace w, string actor, string? requestId, CancellationToken ct)
    {
        var held = await HeldAsync(w.Id, ct);
        var changed = await db.Workspaces.Where(x => x.Id == w.Id && x.PausedAt != null).ExecuteUpdateAsync(u => u.SetProperty(x => x.PausedAt, (DateTime?)null), ct);
        if (changed == 0) return null;
        await activity.LogAsync(w.Id, actor, ActivityActions.EchoResumed, new { held }, requestId, ct);
        if (held > 0) scheduler.Kick();
        return held;
    }

    // --- Stand-up --------------------------------------------------------------------------------------------------

    public async Task<DayWork> WorkAsync(Workspace w, DateOnly from, int days, CancellationToken ct)
    {
        var (a, b) = LocalTime.Range(from, days, w.Timezone);
        var shifts = await db.Shifts.AsNoTracking().Where(s => s.WorkspaceId == w.Id && s.StartedAt >= a && s.StartedAt < b).Select(s => new { s.Id, s.ItemsNew }).ToListAsync(ct);
        var ids = shifts.Select(s => s.Id).ToList();
        var shortlisted = await db.Topics.CountAsync(t => ids.Contains(t.ShiftId) && (t.Status == TopicStatus.Card || t.DecidedAt != null), ct);
        var picked = await db.Topics.CountAsync(t => t.WorkspaceId == w.Id && t.Status == TopicStatus.Picked && t.DecidedAt >= a && t.DecidedAt < b, ct);
        var drafted = await db.ContentPacks.CountAsync(p => p.WorkspaceId == w.Id && p.CreatedAt >= a && p.CreatedAt < b && p.Status != PackStatus.Failed && p.Status != PackStatus.Writing, ct);
        var shorts = await db.Compositions.Where(c => c.WorkspaceId == w.Id && c.Status == RenderStatus.Ready && c.FinishedAt >= a && c.FinishedAt < b).Select(c => c.PackId).Distinct().CountAsync(ct);
        var posts = await db.Publications.AsNoTracking().Where(p => p.WorkspaceId == w.Id && p.PackId != null && p.CreatedAt >= a && p.CreatedAt < b)
            .OrderBy(p => p.CreatedAt).Select(p => new { p.PackId, p.Channel, p.Succeeded, p.PublicAt }).ToListAsync(ct);
        var done = await Live(w.Id, a, b).Where(p => p.PackId != null).OrderBy(p => p.PublicAt ?? p.CreatedAt).Select(p => new { p.PackId, p.Channel }).ToListAsync(ct);
        var uploaded = posts.Where(p => p.Succeeded && p.Channel == ContentChannel.YouTube && p.PublicAt is null).Select(p => p.PackId).Distinct().Count();
        var failed = posts.Where(p => !p.Succeeded && !posts.Any(d => d.Succeeded && d.PackId == p.PackId && d.Channel == p.Channel)).DistinctBy(p => (p.PackId, p.Channel));
        return new DayWork(shifts.Sum(s => s.ItemsNew), shortlisted, picked, drafted, shorts,
            done.DistinctBy(p => (p.PackId, p.Channel)).Select(p => Channel(p.Channel)).ToList(), failed.Select(p => Channel(p.Channel)).ToList(), uploaded);
    }

    /// <summary>
    /// Day 12: posts people could see from a moment in this period. A Short counts when YouTube shows it to everyone, not when it was
    /// uploaded; YouTube is asked every half hour until then.
    /// </summary>
    public IQueryable<Publication> Live(Guid workspaceId, DateTime from, DateTime to) => db.Publications.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && p.Succeeded
        && (p.Channel == ContentChannel.YouTube ? p.PublicAt >= from && p.PublicAt < to : p.CreatedAt >= from && p.CreatedAt < to));

    /// <summary>What only the owner can move forward, newest first; nothing older than two weeks.</summary>
    public async Task<List<WaitingItem>> WaitingAsync(Workspace w, CancellationToken ct)
    {
        var now = Now;
        var since = now.AddDays(-14);
        var list = new List<WaitingItem>();
        var (dayStart, _) = LocalTime.Range(Today(w), 1, w.Timezone);
        var cards = await db.Topics.CountAsync(t => t.WorkspaceId == w.Id && t.Status == TopicStatus.Card && t.BuiltAt >= dayStart, ct);
        if (cards > 0) list.Add(new($"{cards} topic card{(cards == 1 ? "" : "s")} to pick from", "/topics"));

        var packs = await (from p in db.ContentPacks.AsNoTracking()
                           join t in db.Topics.AsNoTracking() on p.TopicId equals t.Id
                           where p.WorkspaceId == w.Id && p.UpdatedAt >= since && p.Status != PackStatus.Discarded
                           orderby p.UpdatedAt descending
                           select new { p.Id, p.Status, p.VideoApprovedAt, p.VideoCompositionId, p.Notes, t.Title, t.Trust }).ToListAsync(ct);
        var ids = packs.Select(p => p.Id).ToList();
        var shorts = (await db.Compositions.AsNoTracking().Where(c => ids.Contains(c.PackId) && c.Status == RenderStatus.Ready)
            .Select(c => new { c.Id, c.PackId, c.FinishedAt }).ToListAsync(ct)).GroupBy(c => c.PackId).ToDictionary(g => g.Key, g => g.MaxBy(c => c.FinishedAt)!.Id);
        var pubs = await db.Publications.AsNoTracking().Where(p => p.PackId != null && ids.Contains(p.PackId.Value)).Select(p => new { p.PackId, p.Channel, p.Succeeded, p.Privacy, p.ScheduledAt }).ToListAsync(ct);
        var planned = await db.ScheduledPosts.AsNoTracking().Where(s => s.PackId != null && ids.Contains(s.PackId.Value) && (s.Status == ScheduleStatus.Scheduled || s.Status == ScheduleStatus.Publishing))
            .Select(s => new { s.PackId, s.Channel }).ToListAsync(ct);
        var connected = await db.ChannelConnections.AsNoTracking().Where(c => c.WorkspaceId == w.Id).ToListAsync(ct);

        var min = await db.TopicSettings.Where(s => s.WorkspaceId == w.Id).Select(s => (int?)s.MinTrust).SingleOrDefaultAsync(ct) ?? Core.Trust.TrustScoring.DefaultMinTrust;
        foreach (var p in packs)
        {
            var link = $"/studio?pack={p.Id}";
            // Never "approve" for a draft that Echo itself would not post.
            var advisedAgainst = p.Trust < min || p.Notes.Any(n => n.StartsWith(FinalEditor.NotWorth, StringComparison.Ordinal));
            if (advisedAgainst && p.Status is (PackStatus.AwaitingApproval or PackStatus.NeedsFixes))
            {
                list.Add(new($"Discard, or look at why Echo would not post it: {p.Title}", link));
                continue;
            }
            if (p.Status == PackStatus.AwaitingApproval) list.Add(new($"Approve the LinkedIn post: {p.Title}", link));
            if (p.Status == PackStatus.NeedsFixes) list.Add(new($"Check a line in the LinkedIn post: {p.Title}", link));
            if (p.Status == PackStatus.PublishFailed) list.Add(new($"LinkedIn refused the post: {p.Title}", link));
            if (pubs.Any(x => x.PackId == p.Id && x.Channel == ContentChannel.YouTube && x.Succeeded && x.Privacy == "private" && !(x.ScheduledAt > now.AddHours(-1)))
                && !pubs.Any(x => x.PackId == p.Id && x.Channel == ContentChannel.YouTube && x.Succeeded && x.Privacy != "private"))
                list.Add(new($"Make the Short public on YouTube: {p.Title}", link));
            if (!shorts.TryGetValue(p.Id, out var latest)) continue;
            if (p.VideoApprovedAt is null || p.VideoCompositionId != latest)
            {
                // A Short that is already out somewhere was approved once; editing its texts later is no new request.
                if (!pubs.Any(x => x.PackId == p.Id && x.Succeeded && x.Channel != ContentChannel.LinkedIn)) list.Add(new($"Approve the Short: {p.Title}", link));
                continue;
            }
            foreach (var ch in new[] { ContentChannel.YouTube, ContentChannel.Instagram })
            {
                var key = ch == ContentChannel.YouTube ? YouTubeConnector.Channel : InstagramConnector.Channel;
                if (w.Kind != WorkspaceKind.Real || connected.All(c => c.Channel != key)) continue;
                if (pubs.Any(x => x.PackId == p.Id && x.Channel == ch && x.Succeeded) || planned.Any(x => x.PackId == p.Id && x.Channel == ch)) continue;
                list.Add(new($"{(pubs.Any(x => x.PackId == p.Id && x.Channel == ch) ? $"{Channel(ch)} failed, try again" : $"Put the Short on {Channel(ch)}")}: {p.Title}", link));
            }
        }
        foreach (var c in connected.Where(_ => w.Kind == WorkspaceKind.Real))
        {
            var (name, warn) = c.Channel == LinkedInConnector.Channel ? ("LinkedIn", ChannelHealth.LinkedInWarning) : c.Channel == YouTubeConnector.Channel ? ("YouTube", ChannelHealth.YouTubeWarning) : ("", TimeSpan.Zero);
            if (name.Length > 0 && c.ExpiresAt - now <= warn)
                list.Add(new($"Reconnect {name}: the sign-in {(c.ExpiresAt <= now ? "has ended" : $"ends {LocalTime.ToLocal(c.ExpiresAt, w.Timezone).ToString("d MMM, HH:mm", CultureInfo.InvariantCulture)}")}", "/settings"));
        }
        return list;
    }

    public async Task<List<UpcomingPost>> UpcomingAsync(Workspace w, TimeSpan ahead, CancellationToken ct)
    {
        var until = Now + ahead;
        var rows = await (from s in db.ScheduledPosts.AsNoTracking()
                          join p in db.ContentPacks.AsNoTracking() on s.PackId equals p.Id
                          join t in db.Topics.AsNoTracking() on p.TopicId equals t.Id
                          where s.WorkspaceId == w.Id && s.Status == ScheduleStatus.Scheduled && s.DueAt <= until
                          orderby s.DueAt
                          select new { s.Channel, s.DueAt, t.Title }).ToListAsync(ct);
        var now = Now;
        // Day 12: Shorts that YouTube itself makes public at a set time.
        var videos = await (from v in db.Publications.AsNoTracking()
                            join p in db.ContentPacks.AsNoTracking() on v.PackId equals p.Id
                            join t in db.Topics.AsNoTracking() on p.TopicId equals t.Id
                            where v.WorkspaceId == w.Id && v.Succeeded && v.Channel == ContentChannel.YouTube && v.PublicAt == null && v.ScheduledAt > now && v.ScheduledAt <= until
                            select new { v.Channel, DueAt = v.ScheduledAt!.Value, t.Title }).ToListAsync(ct);
        return rows.Concat(videos).Select(r => new UpcomingPost(Channel(r.Channel), r.Title, LocalTime.ToLocal(r.DueAt, w.Timezone))).ToList();
    }

    public async Task<Standup> StandupAsync(Workspace w, CancellationToken ct)
    {
        var day = Today(w);
        var paused = await db.Workspaces.Where(x => x.Id == w.Id).Select(x => x.PausedAt).SingleAsync(ct);
        return StandupRules.Compose(day, await WorkAsync(w, day.AddDays(-1), 1, ct), await WorkAsync(w, day, 1, ct), await UpcomingAsync(w, TimeSpan.FromHours(30), ct),
            await WaitingAsync(w, ct), paused is { } p ? $"Echo is paused since {LocalTime.ToLocal(p, w.Timezone).ToString("d MMM, HH:mm", CultureInfo.InvariantCulture)}: no morning shift, and nothing is published." : null);
    }

    // --- Timesheet and KPIs ----------------------------------------------------------------------------------------

    /// <summary>The week's work with its costs. Costs from before the timesheet existed appear as one line per recording.</summary>
    public async Task<Timesheet> TimesheetAsync(Workspace w, DateOnly week, CancellationToken ct)
    {
        week = LocalTime.Monday(week);
        var (a, b) = LocalTime.Range(week, 7, w.Timezone);
        var entries = await db.WorkEntries.AsNoTracking().Where(e => e.WorkspaceId == w.Id && e.StartedAt >= a && e.StartedAt < b).ToListAsync(ct);
        var ids = entries.Select(e => e.Id).ToList();
        var costs = await db.CostEntries.AsNoTracking().Where(c => c.WorkspaceId == w.Id && (c.WorkEntryId != null && ids.Contains(c.WorkEntryId.Value)
            || c.CreatedAt >= a && c.CreatedAt < b && (c.WorkEntryId == null || !db.WorkEntries.Any(e => e.Id == c.WorkEntryId)))).ToListAsync(ct);
        var byEntry = costs.Where(c => c.WorkEntryId is { } id && ids.Contains(id)).ToLookup(c => c.WorkEntryId!.Value);
        var lines = entries.Select(e => new TimesheetLine(e.Task, e.Title, e.PackId, e.StartedAt, e.FinishedAt, Minutes(e.StartedAt, e.FinishedAt), e.Succeeded, e.AiCalls,
            byEntry[e.Id].Sum(c => c.Credits), byEntry[e.Id].Sum(c => c.EstimatedUsd))).ToList();

        var loose = costs.Where(c => c.WorkEntryId is null || !ids.Contains(c.WorkEntryId.Value)).ToList();
        if (loose.Count > 0)
        {
            var packIds = loose.Where(c => c.PackId != null).Select(c => c.PackId!.Value).Distinct().ToList();
            var titles = await db.ContentPacks.Where(p => packIds.Contains(p.Id)).Join(db.Topics, p => p.TopicId, t => t.Id, (p, t) => new { p.Id, t.Title }).ToDictionaryAsync(x => x.Id, x => x.Title, ct);
            lines.AddRange(loose.GroupBy(c => c.RenderId ?? c.WorkEntryId ?? c.Id).Select(g =>
            {
                var (from, to, pack) = (g.Min(c => c.CreatedAt), g.Max(c => c.CreatedAt), g.First().PackId);
                return new TimesheetLine(g.First().RenderId is null ? "Other AI cost" : WorkTasks.Voice, pack is { } id ? titles.GetValueOrDefault(id) ?? "" : "", pack, from, to, Minutes(from, to), true, 0,
                    g.Sum(c => c.Credits), g.Sum(c => c.EstimatedUsd));
            }));
        }
        lines = [.. lines.OrderByDescending(l => l.StartedAt)];
        var totals = lines.GroupBy(l => l.Task).Select(g => new TimesheetTotal(g.Key, g.Count(), Math.Round(g.Sum(l => l.Minutes), 1), g.Sum(l => l.Credits), g.Sum(l => l.Usd)))
            .OrderByDescending(t => t.Usd).ThenByDescending(t => t.Minutes).ToList();
        var stories = await Live(w.Id, a, b).Where(p => p.PackId != null).Select(p => p.PackId).Distinct().CountAsync(ct);
        var usd = lines.Sum(l => l.Usd);
        return new Timesheet(week, lines, totals, Math.Round(lines.Sum(l => l.Minutes), 1), lines.Sum(l => l.Credits), usd, stories, stories == 0 ? null : Math.Round(usd / stories, 3));
    }

    private static double Minutes(DateTime from, DateTime to) => Math.Round(Math.Max(0, (to - from).TotalMinutes), 1);

    public async Task<EchoKpis> KpisAsync(Workspace w, int days, CancellationToken ct)
    {
        var since = Now.AddDays(-days);
        var posts = await Live(w.Id, since, Now.AddDays(1)).Where(p => p.PackId != null).Select(p => new { p.PackId, p.Channel }).ToListAsync(ct);
        var packs = await db.ContentPacks.AsNoTracking().Where(p => p.WorkspaceId == w.Id && p.CreatedAt >= since && p.ApprovedAt != null)
            .Select(p => new { p.Id, From = p.SentAt ?? p.CreatedAt, To = p.ApprovedAt!.Value, p.ApprovedBy }).ToListAsync(ct);
        var ids = packs.Select(p => p.Id).ToList();
        // "Untouched": the approved LinkedIn post is still Echo's own text.
        var touched = await db.Drafts.Where(d => ids.Contains(d.PackId) && d.Channel == ContentChannel.LinkedIn && (d.Origin == "edit" || d.Origin == "rewrite" || d.Origin == "restore")).Select(d => d.PackId).Distinct().ToListAsync(ct);
        var minutes = packs.Where(p => p.ApprovedBy != "echo").Select(p => Math.Max(0, (p.To - p.From).TotalMinutes)).Order().ToList();
        double? median = minutes.Count == 0 ? null : Math.Round(minutes.Count % 2 == 1 ? minutes[minutes.Count / 2] : (minutes[minutes.Count / 2 - 1] + minutes[minutes.Count / 2]) / 2, 1);
        var usd = await db.CostEntries.Where(c => c.WorkspaceId == w.Id && c.CreatedAt >= since).SumAsync(c => c.EstimatedUsd, ct);
        var stories = posts.Select(p => p.PackId).Distinct().Count();
        return new EchoKpis(days, posts.DistinctBy(p => (p.PackId, p.Channel)).GroupBy(p => Channel(p.Channel)).ToDictionary(g => g.Key, g => g.Count()),
            packs.Count, packs.Count - touched.Count, median, stories == 0 ? null : Math.Round(usd / stories, 3));
    }

    // --- Shift log -------------------------------------------------------------------------------------------------

    public async Task<List<ShiftLogEntry>> LogAsync(Workspace w, DateOnly day, CancellationToken ct)
    {
        var (a, b) = LocalTime.Range(day, 1, w.Timezone);
        var rows = await db.ActivityLog.AsNoTracking().Where(x => x.WorkspaceId == w.Id && x.CreatedAt >= a && x.CreatedAt < b).OrderByDescending(x => x.Id).Take(500).ToListAsync(ct);
        var names = await db.WorkspaceMembers.AsNoTracking().Where(m => m.WorkspaceId == w.Id).Select(m => new { m.UserId, m.User!.DisplayName }).ToDictionaryAsync(m => m.UserId.ToString(), m => m.DisplayName, ct);
        string Who(string action, string actor) => action switch
        {
            // The owner asked for these, but the work is Echo's.
            ActivityActions.ShiftRun or ActivityActions.TopicsBuilt or ActivityActions.PackBuilt or ActivityActions.PackRegenerated or ActivityActions.PackRewritten
                or ActivityActions.PackPublished or ActivityActions.PackPublishFailed or ActivityActions.PackYouTubeUploaded or ActivityActions.PackYouTubeDressed or ActivityActions.PackYouTubeFailed
                or ActivityActions.PackInstagramPublished or ActivityActions.PackInstagramFailed or ActivityActions.RenderReady or ActivityActions.ComposeReady => "Echo",
            _ when names.TryGetValue(actor, out var n) => n,
            _ when actor.StartsWith("telegram:", StringComparison.Ordinal) => "Owner, on Telegram",
            _ => "Echo",
        };
        return rows.Select(x => (Row: x, Text: ActivityText.Sentence(x.Action, x.Details))).Where(x => x.Text is not null)
            .Select(x => new ShiftLogEntry(x.Row.CreatedAt, Who(x.Row.Action, x.Row.Actor), x.Text!, Pack(x.Row.Details), ActivityText.IsProblem(x.Row.Action))).ToList();
    }

    private static Guid? Pack(string details)
    {
        try
        {
            using var d = System.Text.Json.JsonDocument.Parse(details);
            return d.RootElement.TryGetProperty("packId", out var p) && p.TryGetGuid(out var id) ? id : null;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }
}
