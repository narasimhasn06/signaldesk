using Microsoft.EntityFrameworkCore;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Uploads;

public sealed record NewUpload(string? FileName, long Bytes);
public sealed record UploadFields(string? Title, string? Description, IReadOnlyList<string>? Tags, string? PlaylistId, string? PlaylistTitle, string? CategoryId,
    bool MadeForKids, string? Privacy, bool? AiContent, bool ToYouTube, bool ToInstagram, string? Caption, bool ShareToFeed, string? PinnedComment);

public sealed record UploadResult(bool Ok, string Message, Upload? Upload = null, string? UploadUrl = null);

/// <summary>
/// Where a video stands on one channel. State: Off, NotReady (Problems say why), Ready, Scheduled, Publishing, Published or Failed (Note says why).
/// Thumbnail (a published YouTube video): Waiting, Set or NotSet; null when there is no picture.
/// </summary>
public sealed record UploadChannel(string Channel, string State, string? Account, IReadOnlyList<string> Problems, string? Note, string? Url, string? StudioUrl,
    DateTime? At, DateTime? PublicAt, string? Privacy, Guid? ScheduleId, string? Thumbnail = null);

/// <summary>Day 13: the cards on the Uploads page: adding a video, its texts, and the owner's one approval.</summary>
public sealed class UploadService(SignalDeskDbContext db, IMediaStorage storage, IVideoTools video, YouTubeClient youTube, YouTubeConnector connector,
    SchedulerSignal signal, IActivityLogger activity, TimeProvider clock)
{
    public static readonly TimeSpan LinkLife = TimeSpan.FromHours(1);
    private static readonly ContentChannel[] Channels = [ContentChannel.YouTube, ContentChannel.Instagram];
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Why this workspace has no uploads, or null.</summary>
    public string? NotHere(Workspace w) => w.Kind == WorkspaceKind.Fictional ? "This is a fictional demo workspace: it has no real channels, so videos can't be added here."
        : w.PermissionLevel == PermissionLevel.L1 ? "This workspace is drafts only (L1), so nothing is published from it."
        : !storage.IsConfigured ? "File storage (Cloudflare R2) is not set up on this server." : null;

    public Task<Upload?> FindAsync(Guid workspaceId, Guid id, CancellationToken ct) =>
        db.Uploads.SingleOrDefaultAsync(u => u.Id == id && u.WorkspaceId == workspaceId, ct);

    /// <summary>A new card and the address its file goes to. Category, AI label and the other lasting choices come from the last video.</summary>
    public async Task<UploadResult> CreateAsync(Workspace w, NewUpload input, string actor, string? requestId, CancellationToken ct)
    {
        if (NotHere(w) is { } why) return new(false, why);
        var name = Path.GetFileName((input.FileName ?? "").Replace('\\', '/')).Trim();
        if (UploadRules.VideoType(name) is not { } type) return new(false, "Add an MP4 or MOV video.");
        if (input.Bytes <= 0) return new(false, "That file is empty.");
        if (input.Bytes > UploadRules.MaxBytes) return new(false, $"That file is {UploadRules.Mb(input.Bytes)} MB; the limit is {UploadRules.Mb(UploadRules.MaxBytes)} MB.");
        if (name.Length > 200) name = name[^200..];

        var last = await db.Uploads.AsNoTracking().Where(u => u.WorkspaceId == w.Id && u.AiContent != null).OrderByDescending(u => u.UpdatedAt).FirstOrDefaultAsync(ct);
        var settings = await db.ContentSettings.AsNoTracking().SingleOrDefaultAsync(s => s.WorkspaceId == w.Id, ct);
        var hasInstagram = await db.ChannelConnections.AnyAsync(c => c.WorkspaceId == w.Id && c.Channel == InstagramConnector.Channel, ct);
        var upload = new Upload
        {
            WorkspaceId = w.Id, FileName = name, ContentType = type, Bytes = input.Bytes, CreatedAt = Now, UpdatedAt = Now, CreatedBy = actor,
            AiContent = last?.AiContent, MadeForKids = last?.MadeForKids ?? false, CategoryId = last?.CategoryId ?? youTube.Options.CategoryId,
            Privacy = last?.Privacy ?? "public", ToInstagram = last?.ToInstagram ?? hasInstagram, ShareToFeed = last?.ShareToFeed ?? true,
            PlaylistId = last is null ? settings?.YouTubePlaylistId : last.PlaylistId, PlaylistTitle = last is null ? settings?.YouTubePlaylistTitle : last.PlaylistTitle,
        };
        upload.VideoKey = $"uploads/{upload.Id:N}/video{(type == "video/quicktime" ? ".mov" : ".mp4")}";
        db.Uploads.Add(upload);
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(w.Id, actor, ActivityActions.UploadAdded, new { uploadId = upload.Id, file = name, mb = UploadRules.Mb(input.Bytes) }, requestId, ct);
        return new(true, "Send the file now.", upload, storage.UploadUrl(upload.VideoKey, type, LinkLife));
    }

    /// <summary>The browser has sent the video: checks that it is all there and reads its length and picture size.</summary>
    public async Task<UploadResult> ArrivedAsync(Upload u, CancellationToken ct)
    {
        if (u.Ready) return new(true, "The video is ready.", u);
        try
        {
            if (await storage.SizeAsync(u.VideoKey, ct) is not { } size) return new(false, "The file didn't arrive. Add it again.", u);
            if (size > UploadRules.MaxBytes) return new(false, $"That file is over {UploadRules.Mb(UploadRules.MaxBytes)} MB.", u);
            var info = await video.ProbeAsync(storage.PublicUrl(u.VideoKey), ct);
            (u.Bytes, u.DurationSeconds, u.Width, u.Height, u.Ready, u.UpdatedAt) = (size, Math.Round(info.Seconds, 2), info.Width, info.Height, true, Now);
        }
        catch (ProviderException ex) { return new(false, ex.Message, u); }
        await db.SaveChangesAsync(ct);
        return new(true, "The video is ready.", u);
    }

    public string ThumbnailUploadUrl(Upload u, out string key)
    {
        // A new name each time: the old picture may still be in a cache.
        key = $"uploads/{u.Id:N}/thumbnail-{Now:yyyyMMddHHmmss}.jpg";
        return storage.UploadUrl(key, "image/jpeg", LinkLife);
    }

    public async Task<UploadResult> ThumbnailArrivedAsync(Upload u, string? key, CancellationToken ct)
    {
        if (await LockedAsync(u, ct) is { } locked) return new(false, locked, u);
        if (key is null || !key.StartsWith($"uploads/{u.Id:N}/thumbnail-", StringComparison.Ordinal) || !key.EndsWith(".jpg", StringComparison.Ordinal)) return new(false, "That isn't this video's thumbnail.", u);
        try
        {
            if (await storage.SizeAsync(key, ct) is not { } size) return new(false, "The thumbnail didn't arrive. Add it again.", u);
            if (size > YouTubeRules.ThumbnailMaxBytes) return new(false, "The thumbnail is over YouTube's 2 MB limit.", u);
        }
        catch (ProviderException ex) { return new(false, ex.Message, u); }
        (u.ThumbnailKey, u.UpdatedAt) = (key, Now);
        await db.SaveChangesAsync(ct);
        return new(true, "Thumbnail saved.", u);
    }

    public async Task<UploadResult> SaveAsync(Upload u, UploadFields f, CancellationToken ct)
    {
        if (await LockedAsync(u, ct) is { } locked) return new(false, locked, u);
        static string T(string? s) => (s ?? "").Replace("\r\n", "\n").Trim();
        var (title, comment, caption, description) = (T(f.Title), T(f.PinnedComment), T(f.Caption), T(f.Description));
        if (title.Length > YouTubeRules.TitleMax) return new(false, $"The title has {title.Length} characters; YouTube allows {YouTubeRules.TitleMax}.", u);
        if (System.Text.Encoding.UTF8.GetByteCount(description) > YouTubeRules.DescriptionMaxBytes) return new(false, "The description is over YouTube's limit of 5,000 bytes.", u);
        if (caption.Length > InstagramRules.CaptionLimit) return new(false, $"The caption has {caption.Length} characters; Instagram allows {InstagramRules.CaptionLimit}.", u);
        if (comment.Length > UploadRules.CommentLimit) return new(false, $"The pinned comment has {comment.Length} characters; keep it under {UploadRules.CommentLimit}.", u);
        var privacy = T(f.Privacy).ToLowerInvariant();
        if (!YouTubeRules.Privacies.Contains(privacy)) return new(false, "Privacy must be private, unlisted or public.", u);
        if (!UploadRules.Categories.ContainsKey(f.CategoryId ?? "")) return new(false, "Choose a category from the list.", u);

        (u.Title, u.Description, u.Caption, u.PinnedComment, u.Privacy, u.CategoryId) = (title, description, caption, comment, privacy, f.CategoryId!);
        u.Tags = [.. (f.Tags ?? []).Select(t => t.Trim().TrimStart('#').Trim()).Where(t => t.Length is > 0 and <= 100).Distinct(StringComparer.OrdinalIgnoreCase).Take(UploadRules.MaxTags)];
        u.PlaylistId = string.IsNullOrWhiteSpace(f.PlaylistId) ? null : Cut(f.PlaylistId.Trim(), 64);
        u.PlaylistTitle = u.PlaylistId is null ? null : Cut(T(f.PlaylistTitle), 200);
        (u.MadeForKids, u.AiContent, u.ToYouTube, u.ToInstagram, u.ShareToFeed, u.UpdatedAt) = (f.MadeForKids, f.AiContent, f.ToYouTube, f.ToInstagram, f.ShareToFeed, Now);
        await db.SaveChangesAsync(ct);
        return new(true, "Saved.", u);
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    private async Task<string?> LockedAsync(Upload u, CancellationToken ct) =>
        await db.ScheduledPosts.AnyAsync(s => s.UploadId == u.Id && (s.Status == ScheduleStatus.Scheduled || s.Status == ScheduleStatus.Publishing), ct)
            ? "This video is approved and waiting to go out: cancel that first to change it." : null;

    /// <summary>Takes the card and its files away. A video that is already published stays on its channels, and so does its card.</summary>
    public async Task<UploadResult> DeleteAsync(Upload u, string actor, string? requestId, CancellationToken ct)
    {
        if (await LockedAsync(u, ct) is { } locked) return new(false, locked, u);
        if (await db.Publications.AnyAsync(p => p.UploadId == u.Id && p.Succeeded, ct)) return new(false, "This video is published, so its card stays as the record.", u);
        try
        {
            await storage.DeleteAsync(u.VideoKey, ct);
            if (u.ThumbnailKey is { } t) await storage.DeleteAsync(t, ct);
        }
        catch (ProviderException ex) { return new(false, ex.Message, u); }
        db.Uploads.Remove(u);
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(u.WorkspaceId, actor, ActivityActions.UploadDeleted, new { uploadId = u.Id, file = u.FileName }, requestId, ct);
        return new(true, "Removed.", null);
    }

    public async Task<List<UploadChannel>> StatesAsync(Upload u, Workspace w, CancellationToken ct)
    {
        var pubs = await db.Publications.AsNoTracking().Where(p => p.UploadId == u.Id).OrderByDescending(p => p.CreatedAt).ToListAsync(ct);
        var plans = await db.ScheduledPosts.AsNoTracking().Where(s => s.UploadId == u.Id).OrderByDescending(s => s.CreatedAt).ToListAsync(ct);
        var accounts = await db.ChannelConnections.AsNoTracking().Where(c => c.WorkspaceId == w.Id).ToListAsync(ct);
        return [.. Channels.Select(c => State(u, w, c, pubs, plans, accounts))];
    }

    private UploadChannel State(Upload u, Workspace w, ContentChannel channel, List<Publication> pubs, List<ScheduledPost> plans, List<ChannelConnection> accounts)
    {
        var name = Key(channel);
        var account = accounts.SingleOrDefault(a => a.Channel == name);
        var done = pubs.FirstOrDefault(p => p.Channel == channel && p.Succeeded);
        var plan = plans.FirstOrDefault(s => s.Channel == channel && s.Status is ScheduleStatus.Scheduled or ScheduleStatus.Publishing && s.Channel == channel);
        UploadChannel S(string state, string? note = null, IReadOnlyList<string>? problems = null) => new(name, state, account?.AccountName, problems ?? [], note, done?.Url,
            channel == ContentChannel.YouTube && done?.ExternalId is { } id ? YouTubeRules.StudioUrl(id) : null, plan?.PublishAt ?? plan?.DueAt, done?.PublicAt ?? (channel == ContentChannel.Instagram ? done?.CreatedAt : null),
            done?.Privacy, plan?.Status == ScheduleStatus.Scheduled ? plan.Id : null);

        if (done is not null)
        {
            var waits = done.Privacy == "private" && done.ScheduledAt > Now;
            return S("Published", null) with { At = waits ? done.ScheduledAt : null,
                Thumbnail = channel != ContentChannel.YouTube || u.ThumbnailKey is null ? null : done.ThumbnailWaitingSince is not null ? "Waiting" : done.ThumbnailSet ? "Set" : "NotSet" };
        }
        if (plan?.Status == ScheduleStatus.Publishing) return S("Publishing");
        if (plan is not null) return S("Scheduled", w.PausedAt is null ? null : "Held: Echo is paused here. It goes out after you resume.");
        if (channel == ContentChannel.YouTube ? !u.ToYouTube : !u.ToInstagram) return S("Off");
        var problems = UploadRules.Problems(u, channel);
        if (account is null) problems.Add($"Connect {Name(channel)} in Settings.");
        else if (account.ExpiresAt <= Now) problems.Add($"The {Name(channel)} connection has expired: reconnect it in Settings.");
        if (channel == ContentChannel.YouTube && !youTube.IsConfigured) problems.Add("YouTube is not set up on this server.");
        if (problems.Count > 0) return S("NotReady", null, problems);
        var failed = pubs.FirstOrDefault(p => p.Channel == channel && !p.Succeeded)?.Error ?? plans.FirstOrDefault(s => s.Channel == channel && s.Status == ScheduleStatus.Failed)?.Note;
        return failed is null ? S("Ready") : S("Failed", failed);
    }

    /// <summary>
    /// The owner's one approval: every chosen channel that doesn't have the video yet gets it, now or at a time. For a public YouTube video with a
    /// time, the file goes up now as private and YouTube makes it public itself.
    /// </summary>
    public async Task<UploadResult> ApproveAsync(Upload u, Workspace w, DateTime? time, string actor, string? requestId, CancellationToken ct)
    {
        if (NotHere(w) is { } why) return new(false, why, u);
        var now = Now;
        var at = time is { } t ? ScheduleRules.Utc(t) : now;
        if (ScheduleRules.Problem(at, now) is { } problem) return new(false, problem, u);
        if (at < now) at = now;
        var states = await StatesAsync(u, w, ct);
        if (states.Any(s => s.State is "Scheduled" or "Publishing")) return new(false, "This video is already on its way.", u);
        var blocked = states.Where(s => s.State == "NotReady").ToList();
        if (blocked.Count > 0) return new(false, string.Join(" ", blocked.SelectMany(s => s.Problems).Distinct()), u);
        var open = states.Where(s => s.State is "Ready" or "Failed").ToList();
        if (open.Count == 0) return new(false, states.Any(s => s.State == "Published") ? "This video is already published." : "Choose YouTube or Instagram first.", u);

        foreach (var s in open)
        {
            var channel = s.Channel == Key(ContentChannel.YouTube) ? ContentChannel.YouTube : ContentChannel.Instagram;
            var early = channel == ContentChannel.YouTube && u.Privacy == "public" && at >= now + UploadRules.PublishAtLead;
            db.ScheduledPosts.Add(new ScheduledPost
            {
                WorkspaceId = w.Id, UploadId = u.Id, Channel = channel, DueAt = early ? now : at, PublishAt = early ? at : null,
                Privacy = channel == ContentChannel.YouTube ? u.Privacy : null, ShareToFeed = u.ShareToFeed, CreatedAt = now, CreatedBy = actor,
            });
        }
        (u.ApprovedAt, u.ApprovedBy, u.UpdatedAt) = (now, actor, now);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return new(false, "This video is already on its way.", u); }   // clicked twice: the database keeps one
        await activity.LogAsync(w.Id, actor, ActivityActions.UploadApproved, new { uploadId = u.Id, title = Label(u), channels = open.Select(s => s.Channel), at }, requestId, ct);
        signal.Kick();
        return new(true, at <= now.AddSeconds(5) ? "Approved: it is going out now. You can close this page." : $"Approved for {Telegram.TopicCards.WhenText(at, w.Timezone)}.", u);
    }

    /// <summary>Sends the thumbnail to YouTube once more; the scheduler does it when the video is processed.</summary>
    public async Task<UploadResult> ThumbnailAgainAsync(Upload u, CancellationToken ct)
    {
        if (u.ThumbnailKey is null) return new(false, "This video has no thumbnail in SignalDesk.", u);
        var p = await db.Publications.Where(x => x.UploadId == u.Id && x.Channel == ContentChannel.YouTube && x.Succeeded).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (p?.ExternalId is null) return new(false, "This video is not on YouTube yet.", u);
        p.ThumbnailWaitingSince = Now;
        await db.SaveChangesAsync(ct);
        signal.Kick();
        return new(true, "The thumbnail is being sent to YouTube.", u);
    }

    public async Task<UploadResult> CancelAsync(Upload u, Guid scheduleId, string actor, string? requestId, CancellationToken ct)
    {
        var changed = await db.ScheduledPosts.Where(s => s.Id == scheduleId && s.UploadId == u.Id && s.Status == ScheduleStatus.Scheduled)
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.Status, ScheduleStatus.Cancelled).SetProperty(s => s.Note, "Cancelled by the owner.").SetProperty(s => s.FinishedAt, Now), ct);
        if (changed == 0) return new(false, "That is already going out or done.", u);
        var channel = await db.ScheduledPosts.Where(s => s.Id == scheduleId).Select(s => s.Channel).SingleAsync(ct);
        await activity.LogAsync(u.WorkspaceId, actor, ActivityActions.UploadCancelled, new { uploadId = u.Id, title = Label(u), channel = Key(channel) }, requestId, ct);
        return new(true, $"Cancelled: nothing goes to {Name(channel)}.", u);
    }

    /// <summary>
    /// Stops everything that is not out yet, on both channels. YouTube already has a timed video and would publish it by itself, so its
    /// publish time is taken off there; the video stays on YouTube as private.
    /// </summary>
    public async Task<UploadResult> CancelAllAsync(Upload u, string actor, string? requestId, CancellationToken ct)
    {
        var stopped = new List<string>();
        foreach (var s in await db.ScheduledPosts.AsNoTracking().Where(s => s.UploadId == u.Id && s.Status == ScheduleStatus.Scheduled).OrderBy(s => s.Channel).ToListAsync(ct))
            if ((await CancelAsync(u, s.Id, actor, requestId, ct)).Ok) stopped.Add(Name(s.Channel));
        var now = Now;
        var note = "";
        var timed = await db.Publications.Where(p => p.UploadId == u.Id && p.Channel == ContentChannel.YouTube && p.Succeeded && p.Privacy == "private" && p.ScheduledAt > now && p.ExternalId != null).ToListAsync(ct);
        foreach (var p in timed)
        {
            try
            {
                var (_, token) = await connector.AccessAsync(u.WorkspaceId, ct);
                await youTube.StopPublishTimeAsync(token, p.ExternalId!, ct);
            }
            catch (HttpRequestException ex)
            {
                return new(false, $"{(stopped.Count > 0 ? $"{string.Join(" and ", stopped)} cancelled, but " : "")}YouTube still publishes it at the set time: {ex.Message} Take the time off in YouTube Studio.", u);
            }
            p.ScheduledAt = null;
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(u.WorkspaceId, actor, ActivityActions.UploadCancelled, new { uploadId = u.Id, title = Label(u), channel = YouTubeConnector.Channel }, requestId, ct);
            stopped.Add("YouTube");
            note = " The video stays on YouTube as private: delete it or publish it in YouTube Studio.";
        }
        return stopped.Count == 0 ? new(false, "Nothing is waiting any more.", u) : new(true, $"Cancelled: nothing goes public on {string.Join(" or ", stopped)}.{note}", u);
    }

    public static string Label(Upload u) => u.Title.Length > 0 ? u.Title : u.FileName;
    public static string Key(ContentChannel c) => c == ContentChannel.YouTube ? YouTubeConnector.Channel : InstagramConnector.Channel;
    public static string Name(ContentChannel c) => c == ContentChannel.YouTube ? "YouTube" : "Instagram";
}
