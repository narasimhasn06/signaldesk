using System.Collections.Concurrent;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Content;

/// <summary>
/// Day 10: where the Short stands on Instagram. State: NotAllowed, NotReady (Reason says what to do), Ready, Failed,
/// Scheduled (waiting for its time), Queued (due: the scheduler picks it up within a minute), Publishing or Published.
/// </summary>
public sealed record InstagramState(string State, string Reason, bool Connected, string? Account, Publication? Post, Publication? LastFailure,
    ScheduledPost? Next);

/// <summary>
/// Day 10: publishes an approved Short to the workspace's Instagram account as a Reel, once per pack. Meta fetches the MP4
/// and the channel-format thumbnail (as the Reels cover) from R2; the caption is the Instagram draft; the AI info label is
/// set. Processing takes up to a few minutes, so the Studio's Publish queues the Reel and the scheduler runs this.
/// </summary>
public sealed class InstagramPublisher(SignalDeskDbContext db, ContentPackService packs, InstagramConnector connector, InstagramClient instagram,
    ThumbnailService thumbnails, TelegramClient telegram, IActivityLogger activity, TimeProvider clock, ILogger<InstagramPublisher> log, PinnedComment pinned)
{
    private static readonly ConcurrentDictionary<Guid, byte> InFlight = new();
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<InstagramState> StateAsync(ContentPack pack, CancellationToken ct)
    {
        var rows = await db.Publications.AsNoTracking().Where(p => p.PackId == pack.Id && p.Channel == ContentChannel.Instagram)
            .OrderByDescending(p => p.CreatedAt).ToListAsync(ct);
        var done = rows.FirstOrDefault(p => p.Succeeded);
        var failed = done is null ? rows.FirstOrDefault(p => !p.Succeeded) : null;
        var next = await db.ScheduledPosts.AsNoTracking()
            .Where(s => s.PackId == pack.Id && s.Channel == ContentChannel.Instagram && (s.Status == ScheduleStatus.Scheduled || s.Status == ScheduleStatus.Publishing))
            .OrderBy(s => s.DueAt).FirstOrDefaultAsync(ct);
        var workspace = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == pack.WorkspaceId, ct);
        var conn = await db.ChannelConnections.AsNoTracking().SingleOrDefaultAsync(c => c.WorkspaceId == pack.WorkspaceId && c.Channel == InstagramConnector.Channel, ct);

        InstagramState S(string state, string reason) => new(state, reason, conn is not null, conn?.AccountName, done, failed, next);

        if (done is not null) return S("Published", $"Published on Instagram{(conn is null ? "" : $" ({conn.AccountName})")}.");
        if (InFlight.ContainsKey(pack.Id) || next?.Status == ScheduleStatus.Publishing)
            return S("Publishing", "Publishing to Instagram: Meta is processing the Reel (usually under a minute).");
        if (workspace.PermissionLevel == PermissionLevel.L1) return S("NotAllowed", "Drafts only (L1): Echo never publishes here.");
        if (workspace.Kind == WorkspaceKind.Fictional) return S("NotAllowed", "Fictional workspace: no real Instagram account is connected.");
        if (next is not null)
            return next.DueAt <= Now
                ? S("Queued", workspace.PausedAt is null ? "Queued: Echo publishes it within a minute." : "Held: Echo is paused. It goes out after you resume.")
                : S("Scheduled", $"Scheduled for {TopicCards.WhenText(next.DueAt, workspace.Timezone)}.");
        if (workspace.PausedAt is not null) return S("NotReady", "Echo is paused: resume it on the Echo page first.");
        if (!instagram.IsConfigured) return S("NotReady", "Set INSTAGRAM_ACCESS_TOKEN and INSTAGRAM_USER_ID in .env to publish to Instagram.");
        if (conn is null) return S("NotReady", "Connect Instagram in Settings first.");
        var (check, latest) = await packs.VideoCheckAsync(pack, ct);
        if (!ContentPackService.VideoApproved(pack, latest))
            return S("NotReady", check.Decision == PublishDecision.Blocked ? check.Reason : "Approve the Short first.");
        if (ContentPackService.Current(pack, ContentChannel.Instagram) is null) return S("NotReady", "This pack has no Instagram caption.");
        return failed is not null ? S("Failed", $"The last try failed: {failed.Error}") : S("Ready", "Ready to publish as a Reel.");
    }

    /// <summary>Creates the Reel, waits for Meta to process it, publishes it. Safe to call again: a pack is published at most once.</summary>
    public async Task<PackResult> PublishAsync(ContentPack pack, bool shareToFeed, string actor, string? requestId, CancellationToken ct,
        bool fromScheduler = false)
    {
        var state = await StateAsync(pack, ct);
        if (state.State == "Published") return new(true, "This Short is already on Instagram.", pack);
        var waiting = state.State is "Queued" or "Scheduled" or "Publishing";
        if (state.State is "NotAllowed" or "NotReady" || (waiting && !fromScheduler)) return new(false, state.Reason, pack);
        // The scheduler runs only posts it owns; re-check the approval the state check skips while a post is waiting.
        if (fromScheduler)
        {
            if (!instagram.IsConfigured) return new(false, "INSTAGRAM_ACCESS_TOKEN and INSTAGRAM_USER_ID are not set.", pack);
            var (check, latestShort) = await packs.VideoCheckAsync(pack, ct);
            if (!ContentPackService.VideoApproved(pack, latestShort))
                return new(false, check.Decision == PublishDecision.Blocked ? check.Reason : "The Short is no longer approved (it was edited): approve it again.", pack);
        }

        var draft = ContentPackService.Current(pack, ContentChannel.Instagram);
        if (draft is null) return new(false, "This pack has no Instagram caption.", pack);
        var short_ = await db.Compositions.SingleOrDefaultAsync(c => c.Id == pack.VideoCompositionId, ct);
        if (short_ is null) return new(false, "There is no approved Short to publish.", pack);
        var caption = InstagramRules.Caption(draft.Body);
        var problems = InstagramRules.Problems(caption, short_.DurationSeconds, short_.Url);
        if (problems.Count > 0) return new(false, string.Join(" ", problems), pack);

        if (!InFlight.TryAdd(pack.Id, 0)) return new(false, "Publishing to Instagram already.", pack);
        var publication = new Publication
        {
            WorkspaceId = pack.WorkspaceId, PackId = pack.Id, DraftId = draft.Id, Channel = ContentChannel.Instagram, CompositionId = short_.Id,
            CreatedAt = Now, CreatedBy = actor,
        };
        var notes = new List<string>();
        try
        {
            var (conn, token) = await connector.AccessAsync(pack.WorkspaceId, ct);
            var ig = conn.AccountId;
            var limit = await instagram.PublishingLimitAsync(token, ig, ct);
            if (InstagramRules.Remaining(limit.Used, limit.Total) == 0)
                throw new HttpRequestException($"Instagram's limit of {limit.Total} API posts in 24 hours is reached. Try again later.");

            var cover = await CoverAsync(short_, notes, ct);
            var o = instagram.Options;
            var container = await instagram.CreateReelAsync(token, ig, new InstagramReel(short_.Url!, caption, cover, shareToFeed, o.AiLabel), ct);
            publication.CommentId = container; // the container id, for support questions
            await WaitAsync(token, container, ct);
            var mediaId = await instagram.PublishAsync(token, ig, container, ct);
            publication.Succeeded = true;
            publication.ExternalId = mediaId;
            publication.Privacy = "public";
            publication.ThumbnailSet = cover is not null;
            publication.CheckedAt = Now;
            try { publication.Url = await instagram.PermalinkAsync(token, mediaId, ct); }
            catch (HttpRequestException ex) { notes.Add($"Published, but the link could not be read ({ex.Message})."); }
            publication.Url ??= $"https://www.instagram.com/{conn.AccountName.TrimStart('@')}/reels/";
            conn.LastUsedAt = Now;
            if (o.AiLabel) notes.Add("AI info label set.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            var message = ex is TaskCanceledException && !ct.IsCancellationRequested ? "Instagram did not answer in time." : ex.Message;
            log.LogWarning("Instagram publish failed for pack {PackId}: {Message}", pack.Id, message);
            publication.Succeeded = false;
            publication.Error = message.Length > 500 ? message[..500] : message;
        }
        finally
        {
            InFlight.TryRemove(pack.Id, out _);
        }

        db.Publications.Add(publication);
        pack.UpdatedAt = Now;
        await db.SaveChangesAsync(CancellationToken.None);
        await activity.LogAsync(pack.WorkspaceId, actor, publication.Succeeded ? ActivityActions.PackInstagramPublished : ActivityActions.PackInstagramFailed,
            new { packId = pack.Id, compositionId = short_.Id, publication.Url, shareToFeed, aiLabel = instagram.Options.AiLabel, publication.Error },
            requestId, CancellationToken.None);
        await TellTelegramAsync(pack, publication, CancellationToken.None);
        await pinned.SendAsync(publication, CancellationToken.None);
        var extra = notes.Count == 0 ? "" : " " + string.Join(" ", notes);
        return publication.Succeeded
            ? new(true, $"Reel published on Instagram: {publication.Url}.{extra}", pack)
            : new(false, $"Instagram did not publish the Reel: {publication.Error}", pack);
    }

    /// <summary>The channel-format thumbnail (face + headline, 1080×1920 JPEG) as the Reels cover; made now if the Short has none.</summary>
    private async Task<string?> CoverAsync(Composition c, List<string> notes, CancellationToken ct)
    {
        if (c.ThumbnailUrl?.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) != true)
        {
            try
            {
                await thumbnails.MakeAsync(c, ct);
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or ProviderException or IOException or InvalidOperationException)
            {
                notes.Add($"No cover: {ex.Message}");
            }
        }
        return InstagramRules.IsPublicUrl(c.ThumbnailUrl) && c.ThumbnailUrl!.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? c.ThumbnailUrl : null;
    }

    private async Task WaitAsync(string token, string container, CancellationToken ct)
    {
        var o = instagram.Options;
        var until = Now.AddSeconds(Math.Max(1, o.MaxWaitSeconds));
        while (true)
        {
            var status = await instagram.ContainerStatusAsync(token, container, ct);
            if (status.Status is "FINISHED" or "PUBLISHED") return;
            if (InstagramRules.Failed.Contains(status.Status))
                throw new HttpRequestException($"Meta could not process the Reel ({status.Status}{(status.Detail is { Length: > 0 } d ? $": {d}" : "")}).");
            if (Now >= until) throw new TimeoutException($"Meta was still processing the Reel after {o.MaxWaitSeconds / 60.0:0.#} minutes. Try Publish again later.");
            if (o.PollSeconds > 0) await Task.Delay(TimeSpan.FromSeconds(o.PollSeconds), ct);
            else await Task.Yield();
        }
    }

    private async Task TellTelegramAsync(ContentPack pack, Publication p, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        var title = await db.Topics.AsNoTracking().Where(t => t.Id == pack.TopicId).Select(t => t.Title).FirstOrDefaultAsync(ct) ?? "";
        var text = p.Succeeded
            ? $"📸 <b>Reel published on Instagram</b>\n<i>{WebUtility.HtmlEncode(title)}</i>\n{p.Url}"
            : $"⚠️ <b>Instagram publish failed</b>\n<i>{WebUtility.HtmlEncode(title)}</i>\n{WebUtility.HtmlEncode(p.Error ?? "")}";
        try { await telegram.SendMessageAsync(telegram.OwnerChatId, text, null, ct); }
        catch (HttpRequestException ex) { log.LogWarning("Telegram Instagram note failed: {Message}", ex.Message); }
    }
}
