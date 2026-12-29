using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Content;

public sealed record ScheduleRequest(string? Channel, DateTime? At, string? Privacy, bool? ShareToFeed);

/// <summary>One line of the calendar: a scheduled post (Scheduled, Publishing, Failed, Cancelled) or a published one (Done).</summary>
/// <summary>PackId for Echo's posts, UploadId for the owner's own videos.</summary>
public sealed record CalendarItem(Guid? ScheduleId, Guid? PackId, Guid? UploadId, string TopicTitle, string Channel, DateTime At, string Status, string? Url,
    string? Note, string? Warning, bool CanCancel);

/// <summary>Wakes the scheduler early (Instagram's Publish now) instead of waiting for its next 30-second tick.</summary>
public sealed class SchedulerSignal
{
    private readonly SemaphoreSlim gate = new(0);
    public void Kick() { if (gate.CurrentCount == 0) gate.Release(); }
    public async Task WaitAsync(TimeSpan max, CancellationToken ct)
    {
        try { await gate.WaitAsync(max, ct); } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }
}

/// <summary>The publishers the pack endpoints use, as one service (Day 9 YouTube, Day 10 Instagram and the scheduler).</summary>
public sealed class ChannelPublishers(YouTubePublisher youTube, InstagramPublisher instagram, ScheduleService schedules)
{
    public YouTubePublisher YouTube => youTube;
    public InstagramPublisher Instagram => instagram;
    public ScheduleService Schedules => schedules;
}

/// <summary>
/// Day 10: posts per channel at a set time. Scheduling checks what the button would (approval, connection); when the time
/// comes the scheduler runs the channel's own publish, which checks everything again, so an edit that withdrew the
/// approval stops the post. One open schedule per pack and channel; scheduling again moves it.
/// </summary>
public sealed class ScheduleService(SignalDeskDbContext db, ContentPackService packs, YouTubePublisher youTube, InstagramPublisher instagram,
    SchedulerSignal signal, TelegramClient telegram, IActivityLogger activity, TimeProvider clock, ILogger<ScheduleService> log, Uploads.UploadPublisher uploads)
{
    public static readonly ContentChannel[] Channels = [ContentChannel.LinkedIn, ContentChannel.YouTube, ContentChannel.Instagram];
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public static ContentChannel? Parse(string? channel) => channel?.Trim().ToLowerInvariant() switch
    {
        "linkedin" => ContentChannel.LinkedIn,
        "youtube" => ContentChannel.YouTube,
        "instagram" => ContentChannel.Instagram,
        _ => null,
    };

    private static string Name(ContentChannel c) => c switch
    {
        ContentChannel.LinkedIn => "LinkedIn",
        ContentChannel.YouTube => "YouTube",
        ContentChannel.Instagram => "Instagram",
        _ => c.ToString(),
    };

    public async Task<PackResult> ScheduleAsync(ContentPack pack, ScheduleRequest input, string actor, string? requestId, CancellationToken ct)
    {
        var channel = Parse(input.Channel);
        if (channel is null) return new(false, "Schedule linkedin, youtube or instagram.", pack);
        var now = Now;
        var at = input.At is { } t ? ScheduleRules.Utc(t) : now;
        var problem = ScheduleRules.Problem(at, now);
        if (problem is not null) return new(false, problem, pack);
        if (at < now) at = now;

        string? privacy = null;
        switch (channel.Value)
        {
            case ContentChannel.LinkedIn:
            {
                var r = await packs.ApproveForLaterAsync(pack, at, actor, actor.StartsWith("telegram:", StringComparison.Ordinal) ? "telegram" : "web", requestId, ct);
                if (!r.Ok) return r;
                break;
            }
            case ContentChannel.YouTube:
            {
                var s = await youTube.StateAsync(pack, ct);
                if (s.State is not ("Ready" or "Failed")) return new(false, s.Reason, pack);
                privacy = (input.Privacy ?? "private").Trim().ToLowerInvariant();
                if (!YouTubeRules.Privacies.Contains(privacy)) return new(false, "Privacy must be private, unlisted or public.", pack);
                break;
            }
            case ContentChannel.Instagram:
            {
                var s = await instagram.StateAsync(pack, ct);
                // A waiting Reel can be moved to another time; a queued one is about to go.
                if (s.State is not ("Ready" or "Failed" or "Scheduled")) return new(false, s.Reason, pack);
                break;
            }
        }

        var row = await db.ScheduledPosts.FirstOrDefaultAsync(s => s.PackId == pack.Id && s.Channel == channel.Value && s.Status == ScheduleStatus.Scheduled, ct);
        if (await db.ScheduledPosts.AnyAsync(s => s.PackId == pack.Id && s.Channel == channel.Value && s.Status == ScheduleStatus.Publishing, ct))
            return new(false, $"{Name(channel.Value)} is publishing this pack right now.", pack);
        if (row is null)
            db.ScheduledPosts.Add(row = new ScheduledPost { WorkspaceId = pack.WorkspaceId, PackId = pack.Id, Channel = channel.Value, CreatedAt = now, CreatedBy = actor });
        row.DueAt = at;
        row.Privacy = privacy;
        row.ShareToFeed = input.ShareToFeed ?? true;
        row.Note = null;
        pack.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.PackScheduled,
            new { packId = pack.Id, channel = Name(channel.Value), at, privacy, shareToFeed = row.ShareToFeed }, requestId, ct);
        var zone = await db.Workspaces.Where(w => w.Id == pack.WorkspaceId).Select(w => w.Timezone).SingleAsync(ct);
        var soon = at <= now.AddSeconds(5);
        if (soon) signal.Kick();
        return new(true, soon
            ? $"Queued: Echo publishes it to {Name(channel.Value)} within a minute."
            : $"Scheduled: {Name(channel.Value)} at {TopicCards.WhenText(at, zone)}.", pack);
    }

    public async Task<PackResult> CancelAsync(ContentPack pack, Guid scheduleId, string actor, string? requestId, CancellationToken ct)
    {
        var row = await db.ScheduledPosts.SingleOrDefaultAsync(s => s.Id == scheduleId && s.PackId == pack.Id, ct);
        if (row is null) return new(false, "That schedule was not found.", pack);
        if (row.Status != ScheduleStatus.Scheduled) return new(false, row.Status == ScheduleStatus.Publishing ? "It is publishing right now." : "It already ran.", pack);
        row.Status = ScheduleStatus.Cancelled;
        row.Note = "Cancelled by the owner.";
        row.FinishedAt = Now;
        await db.SaveChangesAsync(ct);
        if (row.Channel == ContentChannel.LinkedIn) await packs.UnscheduleAsync(pack, ct);
        await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.ScheduleCancelled, new { packId = pack.Id, channel = Name(row.Channel), row.DueAt }, requestId, ct);
        return new(true, row.Channel == ContentChannel.LinkedIn
            ? "Schedule cancelled. The LinkedIn approval was taken back with it: approve again to post."
            : $"Schedule cancelled: nothing goes to {Name(row.Channel)}.", pack);
    }

    /// <summary>The pack's waiting and running schedules, for the Studio.</summary>
    public Task<List<ScheduledPost>> OpenAsync(Guid packId, CancellationToken ct) =>
        db.ScheduledPosts.AsNoTracking().Where(s => s.PackId == packId && (s.Status == ScheduleStatus.Scheduled || s.Status == ScheduleStatus.Publishing))
            .OrderBy(s => s.DueAt).ToListAsync(ct);

    /// <summary>Why a waiting post will not go out as things stand (an edit withdrew the approval), or null.</summary>
    public async Task<string?> WarningAsync(ScheduledPost s, ContentPack pack, CancellationToken ct)
    {
        if (s.Status != ScheduleStatus.Scheduled) return null;
        if (await db.Workspaces.AnyAsync(w => w.Id == s.WorkspaceId && w.PausedAt != null, ct)) return "Held: Echo is paused. It goes out after you resume.";
        if (s.Channel == ContentChannel.LinkedIn)
            return pack.ApprovedAt is null ? "The post was edited after scheduling: approve and schedule it again, or it will not go out." : null;
        var (_, latest) = await packs.VideoCheckAsync(pack, ct);
        return ContentPackService.VideoApproved(pack, latest) ? null : "The Short is no longer approved: approve it again, or this will not go out.";
    }

    /// <summary>Marks posts cut off by a restart as failed (never retried blind: the channel may have received them).</summary>
    public async Task<int> RecoverAsync(CancellationToken ct)
    {
        var cutoff = Now - ScheduleRules.StuckAfter;
        var stuck = await db.ScheduledPosts.Where(s => s.Status == ScheduleStatus.Publishing && s.StartedAt < cutoff).ToListAsync(ct);
        foreach (var s in stuck)
        {
            s.Status = ScheduleStatus.Failed;
            s.Note = "Interrupted (the server restarted while publishing): check the channel before scheduling it again.";
            s.FinishedAt = Now;
        }
        if (stuck.Count > 0) await db.SaveChangesAsync(ct);
        return stuck.Count;
    }

    /// <summary>Publishes every due post, oldest first. Returns how many ran.</summary>
    public async Task<int> RunDueAsync(CancellationToken ct)
    {
        var ran = 0;
        while (!ct.IsCancellationRequested)
        {
            var now = Now;
            var next = await db.ScheduledPosts.AsNoTracking().Where(s => s.Status == ScheduleStatus.Scheduled && s.DueAt <= now && !db.Workspaces.Any(w => w.Id == s.WorkspaceId && w.PausedAt != null))
                .OrderBy(s => s.DueAt).Select(s => s.Id).FirstOrDefaultAsync(ct);
            if (next == Guid.Empty) break;
            // Claim it: only one scheduler (or instance) runs a post.
            var claimed = await db.ScheduledPosts.Where(s => s.Id == next && s.Status == ScheduleStatus.Scheduled && !db.Workspaces.Any(w => w.Id == s.WorkspaceId && w.PausedAt != null))
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, ScheduleStatus.Publishing).SetProperty(s => s.StartedAt, now), ct);
            if (claimed == 0) continue;
            await RunOneAsync(next, ct);
            ran++;
        }
        return ran;
    }

    private async Task RunOneAsync(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var row = await db.ScheduledPosts.SingleAsync(s => s.Id == id, ct);
        var pack = row.PackId is { } packId ? await packs.FindAsync(packId, ct) : null;
        PackResult result;
        var cancelled = false;
        if (row.UploadId is not null)
        {
            try
            {
                var r = await uploads.RunAsync(row, ct);
                result = new(r.Ok, r.Message, null);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or DbUpdateException)
            {
                log.LogError(ex, "Scheduled upload {ScheduleId} failed", id);
                result = new(false, ex.Message, null);
            }
        }
        else if (pack is null) { result = new(false, "The pack no longer exists.", null); cancelled = true; }
        else
        {
            try
            {
                switch (row.Channel)
                {
                    case ContentChannel.LinkedIn when pack.Status == PackStatus.Published:
                        result = new(true, "Already published.", pack);
                        break;
                    case ContentChannel.LinkedIn when pack.ApprovedAt is null:
                        result = new(false, "Not posted: the post was edited after scheduling, which withdrew the approval.", pack);
                        cancelled = true;
                        break;
                    case ContentChannel.LinkedIn:
                        result = await packs.PublishAsync(pack, row.CreatedBy, null, ct);
                        break;
                    case ContentChannel.YouTube:
                        result = await youTube.UploadAsync(pack, new UploadRequest(row.Privacy, null), row.CreatedBy, null, ct);
                        break;
                    case ContentChannel.Instagram:
                        result = await instagram.PublishAsync(pack, row.ShareToFeed, row.CreatedBy, null, ct, fromScheduler: true);
                        break;
                    default:
                        result = new(false, "This channel can't be scheduled.", pack);
                        break;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or DbUpdateException)
            {
                log.LogError(ex, "Scheduled post {ScheduleId} failed", id);
                result = new(false, ex.Message, pack);
            }
        }

        db.ChangeTracker.Clear();
        row = await db.ScheduledPosts.SingleAsync(s => s.Id == id, CancellationToken.None);
        row.Status = result.Ok ? ScheduleStatus.Done : cancelled ? ScheduleStatus.Cancelled : ScheduleStatus.Failed;
        row.Note = result.Message.Length > 600 ? result.Message[..600] : result.Message;
        row.FinishedAt = Now;
        row.PublicationId = await db.Publications.AsNoTracking()
            .Where(p => p.PackId == row.PackId && p.UploadId == row.UploadId && p.Channel == row.Channel)
            .OrderByDescending(p => p.CreatedAt).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(CancellationToken.None);
        await db.SaveChangesAsync(CancellationToken.None);
        await activity.LogAsync(row.WorkspaceId, "scheduler", ActivityActions.ScheduleRan,
            new { packId = row.PackId, uploadId = row.UploadId, channel = Name(row.Channel), status = row.Status.ToString(), row.Note }, null, CancellationToken.None);
        // YouTube and Instagram tell Telegram themselves; LinkedIn and posts that never started get a line here.
        if (!result.Ok && row.UploadId is null && (row.Channel == ContentChannel.LinkedIn || cancelled)) await TellTelegramAsync(row, pack, CancellationToken.None);
    }

    private async Task TellTelegramAsync(ScheduledPost row, ContentPack? pack, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        var title = pack is null ? "" : await db.Topics.AsNoTracking().Where(t => t.Id == pack.TopicId).Select(t => t.Title).FirstOrDefaultAsync(ct) ?? "";
        var text = $"⏰ <b>Scheduled {Name(row.Channel)} post {(row.Status == ScheduleStatus.Cancelled ? "stopped" : "failed")}</b>\n" +
                   $"<i>{WebUtility.HtmlEncode(title)}</i>\n{WebUtility.HtmlEncode(row.Note ?? "")}";
        try { await telegram.SendMessageAsync(telegram.OwnerChatId, text, null, ct); }
        catch (HttpRequestException ex) { log.LogWarning("Telegram schedule note failed: {Message}", ex.Message); }
    }

    /// <summary>Everything planned or posted between from and to: schedules (any status) and publications without one.</summary>
    public async Task<List<CalendarItem>> CalendarAsync(Guid workspaceId, DateTime from, DateTime to, bool canCancel, CancellationToken ct)
    {
        var now = Now;
        // A video that YouTube makes public itself stands at that time, also while it is still private.
        var rows = await db.ScheduledPosts.AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId && (s.PublishAt ?? s.DueAt) >= from && (s.PublishAt ?? s.DueAt) < to).ToListAsync(ct);
        var pubs = await db.Publications.AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId && p.Succeeded && (p.PublicAt ?? p.ScheduledAt ?? p.CreatedAt) >= from && (p.PublicAt ?? p.ScheduledAt ?? p.CreatedAt) < to
                && (p.Channel == ContentChannel.LinkedIn || p.Channel == ContentChannel.YouTube || p.Channel == ContentChannel.Instagram))
            .ToListAsync(ct);
        var packIds = rows.Select(r => r.PackId).Concat(pubs.Select(p => p.PackId)).OfType<Guid>().Distinct().ToList();
        var titles = await db.ContentPacks.AsNoTracking().Where(p => packIds.Contains(p.Id))
            .Join(db.Topics.AsNoTracking(), p => p.TopicId, t => t.Id, (p, t) => new { p.Id, t.Title }).ToDictionaryAsync(x => x.Id, x => x.Title, ct);
        var uploadIds = rows.Select(r => r.UploadId).Concat(pubs.Select(p => p.UploadId)).OfType<Guid>().Distinct().ToList();
        foreach (var u in await db.Uploads.AsNoTracking().Where(u => uploadIds.Contains(u.Id)).Select(u => new { u.Id, u.Title, u.FileName }).ToListAsync(ct))
            titles[u.Id] = u.Title.Length > 0 ? u.Title : u.FileName;
        string Title(Guid? pack, Guid? upload) => titles.GetValueOrDefault(pack ?? upload ?? Guid.Empty) ?? "";
        var linked = rows.Where(r => r.PublicationId is not null).Select(r => r.PublicationId!.Value).ToHashSet();
        var results = await db.Publications.AsNoTracking().Where(p => linked.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

        var items = new List<CalendarItem>();
        foreach (var r in rows)
        {
            string? warning = null;
            if (r.Status == ScheduleStatus.Scheduled && r.PackId is { } pid && await packs.FindAsync(pid, ct) is { } pack) warning = await WarningAsync(r, pack, ct);
            var result = r.Status == ScheduleStatus.Done && r.PublicationId is { } id ? results.GetValueOrDefault(id) : null;
            var waits = result is not null && result.PublicAt is null && result.ScheduledAt > now;
            items.Add(new CalendarItem(r.Id, r.PackId, r.UploadId, Title(r.PackId, r.UploadId), Name(r.Channel).ToLowerInvariant(),
                waits ? result!.ScheduledAt!.Value : r.Status == ScheduleStatus.Done ? r.PublishAt ?? r.FinishedAt ?? r.DueAt : r.PublishAt ?? r.DueAt,
                waits ? nameof(ScheduleStatus.Scheduled) : r.Status.ToString(), result?.Url,
                waits ? "On YouTube as private; YouTube makes it public at this time." : r.Note, warning,
                canCancel && r.Status == ScheduleStatus.Scheduled));
        }
        foreach (var p in pubs.Where(p => !linked.Contains(p.Id)))
        {
            var waits = p.PublicAt is null && p.ScheduledAt > now;
            items.Add(new CalendarItem(null, p.PackId, p.UploadId, Title(p.PackId, p.UploadId), Name(p.Channel).ToLowerInvariant(), p.PublicAt ?? p.ScheduledAt ?? p.CreatedAt,
                waits ? nameof(ScheduleStatus.Scheduled) : "Done", p.Url, waits ? "On YouTube as private; YouTube makes it public at this time."
                    : p.CompositionId is null && p.UploadId is null && p.Channel == ContentChannel.YouTube ? "Uploaded by hand" : null, null, false));
        }
        return [.. items.OrderBy(i => i.At)];
    }
}
