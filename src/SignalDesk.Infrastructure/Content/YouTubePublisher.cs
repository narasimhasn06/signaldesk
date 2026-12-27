using System.Collections.Concurrent;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Content;

/// <summary>
/// Day 9: where the Short stands on YouTube. State: NotAllowed (fictional or drafts-only workspace), NotReady (something to
/// do first: Reason says what), Ready (Upload works), Uploading, Uploaded or Failed.
/// </summary>
public sealed record YouTubeState(string State, string Reason, bool Connected, int Remaining, int MaxPerDay, bool Audited,
    Publication? Upload, Publication? LastFailure, string? Account = null);

public sealed record UploadRequest(string? Privacy, DateTime? PublishAt);

/// <summary>
/// Day 9: uploads an approved Short to the workspace's YouTube channel (videos.insert), once per pack, at most
/// <c>MaxUploadsPerDay</c> per workspace in any 24 hours. The video file comes from R2; the title, description and tags
/// from the YouTube draft; the AI disclosure is always set. The link goes to <c>publications</c> and to Telegram.
/// </summary>
public sealed class YouTubePublisher(SignalDeskDbContext db, ContentPackService packs, YouTubeConnector connector, YouTubeClient youTube,
    IMediaStorage storage, ThumbnailService thumbnails, TelegramClient telegram, IActivityLogger activity, TimeProvider clock, ILogger<YouTubePublisher> log, PinnedComment pinned)
{
    private static readonly ConcurrentDictionary<Guid, byte> InFlight = new();
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<YouTubeState> StateAsync(ContentPack pack, CancellationToken ct)
    {
        var o = youTube.Options;
        var rows = await db.Publications.AsNoTracking().Where(p => p.PackId == pack.Id && p.Channel == ContentChannel.YouTube)
            .OrderByDescending(p => p.CreatedAt).ToListAsync(ct);
        var done = rows.FirstOrDefault(p => p.Succeeded);
        var failed = done is null ? rows.FirstOrDefault(p => !p.Succeeded) : null;
        var since = Now.AddHours(-24);
        // API uploads only (they carry the composition); a link pasted after a hand upload costs no API quota.
        var used = await db.Publications.AsNoTracking()
            .CountAsync(p => p.WorkspaceId == pack.WorkspaceId && p.Channel == ContentChannel.YouTube && p.Succeeded && p.CompositionId != null
                && p.CreatedAt > since, ct);
        var remaining = YouTubeRules.Remaining(used, o.MaxUploadsPerDay);
        var workspace = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == pack.WorkspaceId, ct);
        var conn = await db.ChannelConnections.AsNoTracking().SingleOrDefaultAsync(c => c.WorkspaceId == pack.WorkspaceId && c.Channel == YouTubeConnector.Channel, ct);
        var connected = conn is not null;

        YouTubeState S(string state, string reason) => new(state, reason, connected, remaining, o.MaxUploadsPerDay, o.Audited, done, failed, conn?.AccountName);

        if (done is not null) return S("Uploaded", UploadedReason(done, workspace.Timezone));
        if (InFlight.ContainsKey(pack.Id)) return S("Uploading", "Uploading to YouTube…");
        if (workspace.PermissionLevel == PermissionLevel.L1) return S("NotAllowed", "Drafts only (L1): Echo never uploads here.");
        if (workspace.Kind == WorkspaceKind.Fictional) return S("NotAllowed", "Fictional workspace: no real YouTube channel is connected.");
        if (workspace.PausedAt is not null) return S("NotReady", "Echo is paused: resume it on the Echo page first.");
        if (!youTube.IsConfigured) return S("NotReady", "Set GOOGLE_CLIENT_ID and GOOGLE_CLIENT_SECRET in .env to upload to YouTube.");
        if (conn is null) return S("NotReady", "Connect YouTube in Settings first.");
        if (conn.ExpiresAt <= Now) return S("NotReady", "The YouTube connection has expired: reconnect it in Settings.");
        var (check, latest) = await packs.VideoCheckAsync(pack, ct);
        if (!ContentPackService.VideoApproved(pack, latest))
            return S("NotReady", check.Decision == PublishDecision.Blocked ? check.Reason : "Approve the Short first.");
        if (remaining == 0) return S("NotReady", $"{o.MaxUploadsPerDay} uploads in the last 24 hours: the daily limit is reached. Try again later.");
        if (failed?.Error == DeletedNote) return S("Ready", "The earlier video was deleted on YouTube: ready to upload again.");
        var reason = failed is not null ? $"The last try failed: {failed.Error}" : "Ready to upload.";
        return S(failed is not null ? "Failed" : "Ready", reason);
    }

    private string UploadedReason(Publication p, string timeZone)
    {
        var privacy = p.Privacy ?? "private";
        var how = p.CompositionId is null ? "Uploaded by hand in YouTube Studio" : "Uploaded by SignalDesk";
        if (p.ScheduledAt is { } at && privacy == "private" && at > Now && youTube.Options.Audited)
            return $"{how}; YouTube makes it public at {TopicCards.WhenText(at, timeZone)}.";
        return privacy switch
        {
            "public" => $"{how}, public.",
            "unlisted" => $"{how}, unlisted (only people with the link can watch).",
            _ when p.CompositionId is not null && !youTube.Options.Audited => LockedNote,
            _ => $"{how}, private. Make it public in YouTube Studio when you're ready.",
        };
    }

    public const string DeletedNote = "Deleted on YouTube.";

    /// <summary>
    /// YouTube may lock uploads from a project that hasn't passed the audit as private (its help pages say so). On 23 Dec 2026
    /// it let the owner switch the first Day 9 upload to public in YouTube Studio, so the note says what to try first.
    /// </summary>
    public const string LockedNote = "Uploaded as private. Make it public in YouTube Studio (Visibility → Public), then Check status here. " +
        "If YouTube has locked it (possible until Google's API audit passes), upload the MP4 by hand and paste its link below.";

    /// <summary>The owner's Upload. Safe to call again: a pack is uploaded at most once.</summary>
    public async Task<PackResult> UploadAsync(ContentPack pack, UploadRequest input, string actor, string? requestId, CancellationToken ct)
    {
        var state = await StateAsync(pack, ct);
        if (state.State == "Uploaded") return new(true, "This Short is already on YouTube.", pack);
        if (state.State is "NotAllowed" or "NotReady" or "Uploading") return new(false, state.Reason, pack);

        var draft = ContentPackService.Current(pack, ContentChannel.YouTube);
        if (draft is null) return new(false, "This pack has no YouTube draft.", pack);
        var short_ = await db.Compositions.AsNoTracking().SingleAsync(c => c.Id == pack.VideoCompositionId, ct);
        if (string.IsNullOrEmpty(short_.Key)) return new(false, "The finished Short has no stored file: re-compose it.", pack);
        var language = await db.BrandProfiles.AsNoTracking().Where(b => b.WorkspaceId == pack.WorkspaceId).Select(b => b.ShortLanguage).FirstOrDefaultAsync(ct);
        var privacy = (input.Privacy ?? "private").Trim().ToLowerInvariant();
        if (!YouTubeRules.Privacies.Contains(privacy)) return new(false, "Privacy must be private, unlisted or public.", pack);
        if (input.PublishAt is not null && !youTube.Options.Audited)
            return new(false, "Scheduling needs Google's YouTube API audit: until then YouTube may lock API uploads private, so a publish time might never take effect.", pack);
        var publishAt = input.PublishAt is { } at ? DateTime.SpecifyKind(at.Kind == DateTimeKind.Local ? at.ToUniversalTime() : at, DateTimeKind.Utc) : (DateTime?)null;
        var meta = YouTubeRules.Build(draft.Title, draft.Body, draft.Tags, language, privacy, publishAt, youTube.Options.CategoryId);
        var problems = YouTubeRules.Problems(meta, short_.DurationSeconds, Now);
        if (problems.Count > 0) return new(false, string.Join(" ", problems), pack);

        if (!InFlight.TryAdd(pack.Id, 0)) return new(false, "Uploading to YouTube already.", pack);
        var extras = new List<string>();
        var publication = new Publication
        {
            WorkspaceId = pack.WorkspaceId, PackId = pack.Id, DraftId = draft.Id, Channel = ContentChannel.YouTube, CompositionId = short_.Id,
            ScheduledAt = meta.PublishAt, CreatedAt = Now, CreatedBy = actor,
        };
        try
        {
            var (conn, token) = await connector.AccessAsync(pack.WorkspaceId, ct);
            var video = await storage.GetAsync(short_.Key, ct);
            var (id, gotPrivacy) = await youTube.UploadAsync(token, meta, video, ct);
            publication.Succeeded = true;
            publication.ExternalId = id;
            publication.Url = YouTubeRules.ShortUrl(id);
            publication.SeeOnYouTube(gotPrivacy ?? meta.Privacy, null, null, Now);
            publication.CheckedAt = Now;
            conn.LastUsedAt = Now;
            extras = await ExtrasAsync(publication, pack, short_.Id, token, conn.Scopes, false, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ProviderException)
        {
            var message = ex switch
            {
                TaskCanceledException => "YouTube did not answer in time.",
                ProviderException => $"The Short's file could not be read from storage ({ex.Message}).",
                _ => ex.Message,
            };
            log.LogWarning("YouTube upload failed for pack {PackId}: {Message}", pack.Id, message);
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
        await activity.LogAsync(pack.WorkspaceId, actor, publication.Succeeded ? ActivityActions.PackYouTubeUploaded : ActivityActions.PackYouTubeFailed,
            new { packId = pack.Id, compositionId = short_.Id, publication.Url, privacy = publication.Privacy, scheduledAt = publication.ScheduledAt, publication.Error },
            requestId, CancellationToken.None);
        await TellTelegramAsync(pack, publication, CancellationToken.None);
        if (publication.PublicAt is not null) await pinned.SendAsync(publication, CancellationToken.None);
        return publication.Succeeded
            ? new(true, $"Short uploaded to YouTube ({publication.Privacy}): {publication.Url}.{Join(extras)}", pack)
            : new(false, $"YouTube refused the upload: {publication.Error}", pack);
    }

    private static string Join(List<string> notes) => notes.Count == 0 ? "" : " " + string.Join(" ", notes);

    /// <summary>
    /// After an upload (or for a recorded video, from the Studio button): sets the Short's thumbnail and adds the video to the
    /// workspace's playlist. Each part is tried on its own; a failure becomes a note, never a failed upload.
    /// </summary>
    private async Task<List<string>> ExtrasAsync(Publication pub, ContentPack pack, Guid? compositionId, string token, string? scopes, bool remake,
        CancellationToken ct)
    {
        var notes = new List<string>();
        var id = pub.ExternalId!;
        if (!pub.ThumbnailSet || remake)
        {
            var c = compositionId is { } cid ? await db.Compositions.SingleOrDefaultAsync(x => x.Id == cid, ct) : null;
            if (c is null) notes.Add("No thumbnail: there is no finished Short.");
            else
            {
                try
                {
                    // The channel's format (face + headline). A Short composed before Day 9 only has the title card, and the
                    // Studio button always makes a fresh one.
                    if (remake || c.ThumbnailUrl?.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) != true) await thumbnails.MakeAsync(c, ct);
                    var key = ThumbnailService.CurrentKey(c);
                    var image = await storage.GetAsync(key, ct);
                    if (image.Length > YouTubeRules.ThumbnailMaxBytes) notes.Add("Thumbnail not set: it is over YouTube's 2 MB limit.");
                    else
                    {
                        await youTube.SetThumbnailAsync(token, id, image, key.EndsWith(".jpg", StringComparison.Ordinal) ? "image/jpeg" : "image/png", ct);
                        pub.ThumbnailSet = true;
                        // Right after an upload YouTube may drop it: it is sent once more when the video is processed.
                        if (!remake) pub.ThumbnailWaitingSince = Now;
                        notes.Add("Thumbnail set.");
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or ProviderException or IOException)
                {
                    notes.Add($"Thumbnail not set: {ex.Message}");
                }
            }
        }
        var settings = await db.ContentSettings.AsNoTracking().SingleOrDefaultAsync(x => x.WorkspaceId == pack.WorkspaceId, ct);
        if (settings?.YouTubePlaylistId is { Length: > 0 } playlist && pub.PlaylistId != playlist)
        {
            if (!YouTubeOptions.CanManage(scopes)) notes.Add("Not added to the playlist: reconnect YouTube in Settings to allow playlists.");
            else
            {
                try
                {
                    await youTube.AddToPlaylistAsync(token, playlist, id, ct);
                    pub.PlaylistId = playlist;
                    notes.Add($"Added to the playlist \"{settings.YouTubePlaylistTitle}\".");
                }
                catch (HttpRequestException ex)
                {
                    notes.Add($"Not added to the playlist: {ex.Message}");
                }
            }
        }
        // The Day 9 first cut noted that thumbnails were skipped; drop that note once one is set.
        if (pub.ThumbnailSet) pack.Notes = [.. pack.Notes.Where(n => !n.StartsWith("YouTube thumbnail not uploaded", StringComparison.Ordinal))];
        return notes;
    }

    /// <summary>The Studio's "Apply thumbnail and playlist" for the pack's recorded video (an API upload or a hand upload).</summary>
    public async Task<PackResult> ApplyExtrasAsync(ContentPack pack, string actor, string? requestId, CancellationToken ct)
    {
        var pub = await db.Publications.Where(p => p.PackId == pack.Id && p.Channel == ContentChannel.YouTube && p.Succeeded)
            .OrderByDescending(p => p.CreatedAt).FirstOrDefaultAsync(ct);
        if (pub?.ExternalId is null) return new(false, "This Short is not on YouTube yet.", pack);
        try
        {
            var (conn, token) = await connector.AccessAsync(pack.WorkspaceId, ct);
            // The newest finished Short's thumbnail, freshly made, and the playlist if it isn't set yet.
            var latest = await db.Compositions.Where(x => x.PackId == pack.Id && x.Status == RenderStatus.Ready)
                .OrderByDescending(x => x.CreatedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            var notes = await ExtrasAsync(pub, pack, latest ?? pack.VideoCompositionId ?? pub.CompositionId, token, conn.Scopes, true, ct);
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.PackYouTubeDressed,
                new { packId = pack.Id, pub.Url, extras = notes }, requestId, ct);
            return new(true, string.Join(" ", notes.Where(n => n.Length > 0).DefaultIfEmpty("Nothing to do.")), pack);
        }
        catch (HttpRequestException ex)
        {
            return new(false, ex.Message, pack);
        }
    }

    /// <summary>
    /// The owner uploaded the Short by hand (YouTube Studio) and pastes its link: it is recorded as this pack's YouTube
    /// publication, replacing a locked API copy in the Studio view. No API quota is used.
    /// </summary>
    public async Task<PackResult> RecordManualAsync(ContentPack pack, string? link, string actor, string? requestId, CancellationToken ct)
    {
        var workspace = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == pack.WorkspaceId, ct);
        if (workspace.Kind == WorkspaceKind.Fictional || workspace.PermissionLevel == PermissionLevel.L1)
            return new(false, "This workspace never publishes to a real channel.", pack);
        var id = YouTubeRules.VideoId(link);
        if (id is null) return new(false, "That isn't a YouTube video link. Paste the link from YouTube Studio's Share or Copy link.", pack);
        var existing = await db.Publications.FirstOrDefaultAsync(p => p.PackId == pack.Id && p.Channel == ContentChannel.YouTube && p.Succeeded && p.ExternalId == id, ct);
        if (existing is not null) return new(true, "That video is already recorded for this pack.", pack);
        var draft = ContentPackService.Current(pack, ContentChannel.YouTube);
        db.Publications.Add(new Publication
        {
            WorkspaceId = pack.WorkspaceId, PackId = pack.Id, DraftId = draft?.Id ?? Guid.Empty, Channel = ContentChannel.YouTube, Succeeded = true,
            ExternalId = id, Url = YouTubeRules.ShortUrl(id), Privacy = "public", PublicAt = Now, CreatedAt = Now, CreatedBy = actor,
        });
        pack.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(pack.WorkspaceId, actor, ActivityActions.PackYouTubeUploaded,
            new { packId = pack.Id, url = YouTubeRules.ShortUrl(id), byHand = true }, requestId, ct);
        return new(true, $"Saved: {YouTubeRules.ShortUrl(id)}. Use Check status on YouTube to confirm it's public.", pack);
    }

    /// <summary>Reads the video's privacy back from YouTube (for example after a hand upload, or once the audit passes).</summary>
    public async Task<PackResult> RefreshAsync(ContentPack pack, CancellationToken ct)
    {
        var row = await db.Publications.Where(p => p.PackId == pack.Id && p.Channel == ContentChannel.YouTube && p.Succeeded)
            .OrderByDescending(p => p.CreatedAt).FirstOrDefaultAsync(ct);
        if (row?.ExternalId is null) return new(false, "This Short is not on YouTube yet.", pack);
        try
        {
            var (_, token) = await connector.AccessAsync(pack.WorkspaceId, ct);
            var status = await youTube.GetVideoStatusAsync(token, row.ExternalId, ct);
            row.CheckedAt = Now;
            if (!status.Found)
            {
                // Deleted in YouTube Studio: the record stays as history, no longer as this pack's video, so the Short can go up again.
                row.Succeeded = false;
                row.Error = DeletedNote;
                pack.UpdatedAt = Now;
                await db.SaveChangesAsync(ct);
                await activity.LogAsync(pack.WorkspaceId, "system", ActivityActions.PackYouTubeFailed,
                    new { packId = pack.Id, row.Url, deletedOnYouTube = true }, null, ct);
                return new(true, "That video is no longer on YouTube (deleted), so this pack can upload the Short again.", pack);
            }
            var wasPublic = row.PublicAt is not null;
            row.SeeOnYouTube(status.Privacy, status.PublishAt, status.PublishedAt, Now);
            await db.SaveChangesAsync(ct);
            if (!wasPublic && row.PublicAt is not null) await pinned.SendAsync(row, ct);
            var extra = status.Problem is { Length: > 0 } p ? $" YouTube says: {p}." : "";
            return new(true, $"YouTube says: {row.Privacy}{(status.UploadStatus is { } u ? $", {u}" : "")}.{extra}", pack);
        }
        catch (HttpRequestException ex)
        {
            return new(false, ex.Message, pack);
        }
    }

    private async Task TellTelegramAsync(ContentPack pack, Publication p, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        var title = await db.Topics.AsNoTracking().Where(t => t.Id == pack.TopicId).Select(t => t.Title).FirstOrDefaultAsync(ct) ?? "";
        var text = p.Succeeded
            ? $"▶️ <b>Short uploaded to YouTube</b> ({WebUtility.HtmlEncode(p.Privacy ?? "private")})\n<i>{WebUtility.HtmlEncode(title)}</i>\n{p.Url}" +
              (p.Privacy == "private" && !youTube.Options.Audited ? "\nLocked private until the API audit passes: check the title, description and AI label in YouTube Studio: " + YouTubeRules.StudioUrl(p.ExternalId!) : "")
            : $"⚠️ <b>YouTube upload failed</b>\n<i>{WebUtility.HtmlEncode(title)}</i>\n{WebUtility.HtmlEncode(p.Error ?? "")}";
        try { await telegram.SendMessageAsync(telegram.OwnerChatId, text, null, ct); }
        catch (HttpRequestException ex) { log.LogWarning("Telegram YouTube note failed: {Message}", ex.Message); }
    }
}
