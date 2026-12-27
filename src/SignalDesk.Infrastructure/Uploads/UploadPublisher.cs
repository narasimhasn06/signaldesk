using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Uploads;

/// <summary>
/// Day 13: sends one approved video to one channel. Only the scheduler calls it, and it checks everything again: a channel that already has
/// the video never gets it twice. The file is passed from R2 to YouTube as it is read; Instagram fetches it from R2 itself.
/// </summary>
public sealed class UploadPublisher(SignalDeskDbContext db, IMediaStorage storage, YouTubeConnector youTubeAccess, YouTubeClient youTube, InstagramConnector instagramAccess,
    ReelSender reels, PinnedComment pinned, TelegramClient telegram, IActivityLogger activity, TimeProvider clock, ILogger<UploadPublisher> log)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<UploadResult> RunAsync(ScheduledPost plan, CancellationToken ct)
    {
        var u = await db.Uploads.SingleOrDefaultAsync(x => x.Id == plan.UploadId, ct);
        if (u is null) return new(false, "The video's card no longer exists.");
        if (await db.Publications.AnyAsync(p => p.UploadId == u.Id && p.Channel == plan.Channel && p.Succeeded, ct)) return new(true, "Already published.", u);
        var name = UploadService.Name(plan.Channel);
        if (UploadRules.Problems(u, plan.Channel) is { Count: > 0 } problems) return new(false, string.Join(" ", problems), u);

        var publication = new Publication { WorkspaceId = u.WorkspaceId, UploadId = u.Id, Channel = plan.Channel, CreatedAt = Now, CreatedBy = plan.CreatedBy };
        var notes = new List<string>();
        try
        {
            if (plan.Channel == ContentChannel.YouTube) await YouTubeAsync(u, plan, publication, notes, ct);
            else
            {
                var (account, token) = await instagramAccess.AccessAsync(u.WorkspaceId, ct);
                var reel = new InstagramReel(storage.PublicUrl(u.VideoKey), InstagramRules.Caption(u.Caption), u.ThumbnailKey is { } k ? storage.PublicUrl(k) : null, plan.ShareToFeed, u.AiContent == true);
                if (await reels.SendAsync(account, token, reel, publication, ct) is { } note) notes.Add(note);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or ProviderException or IOException && !publication.Succeeded)
        {
            var message = ex is TaskCanceledException ? $"{name} did not answer in time." : ex.Message;
            log.LogWarning("{Channel} refused upload {UploadId}: {Message}", name, u.Id, message);
            publication.Error = message.Length > 500 ? message[..500] : message;
        }

        db.Publications.Add(publication);
        u.UpdatedAt = Now;
        await db.SaveChangesAsync(CancellationToken.None);
        var title = UploadService.Label(u);
        await activity.LogAsync(u.WorkspaceId, plan.CreatedBy, publication.Succeeded ? ActivityActions.UploadPublished : ActivityActions.UploadFailed,
            new { uploadId = u.Id, title, channel = UploadService.Key(plan.Channel), publication.Url, publication.Privacy, publicAt = publication.ScheduledAt, publication.Error }, null, CancellationToken.None);
        await TellAsync(u, plan.Channel, publication, notes, CancellationToken.None);
        if (publication.PublicAt is not null || plan.Channel == ContentChannel.Instagram) await pinned.SendAsync(publication, CancellationToken.None);
        return publication.Succeeded ? new(true, $"On {name}: {publication.Url}. {string.Join(" ", notes)}".Trim(), u) : new(false, $"{name} refused the video: {publication.Error}", u);
    }

    private async Task YouTubeAsync(Upload u, ScheduledPost plan, Publication publication, List<string> notes, CancellationToken ct)
    {
        var since = Now.AddHours(-24);
        var used = await db.Publications.CountAsync(p => p.WorkspaceId == u.WorkspaceId && p.Channel == ContentChannel.YouTube && p.Succeeded && p.UploadId != null && p.CreatedAt > since, ct);
        if (used >= youTube.Options.MaxOwnUploadsPerDay) throw new HttpRequestException($"{youTube.Options.MaxOwnUploadsPerDay} videos went to YouTube in the last 24 hours, which is SignalDesk's limit. Try again later.");

        var (account, token) = await youTubeAccess.AccessAsync(u.WorkspaceId, ct);
        var language = await db.BrandProfiles.Where(b => b.WorkspaceId == u.WorkspaceId).Select(b => b.ShortLanguage).FirstOrDefaultAsync(ct);
        // Held back too long (Echo paused, server down): the promised time has passed, so it goes out public at once.
        var publishAt = plan.PublishAt > Now.AddMinutes(5) ? plan.PublishAt : null;
        var meta = UploadRules.YouTube(u, language, publishAt);
        var (file, bytes) = await storage.OpenAsync(u.VideoKey, ct);
        await using (file)
        {
            var (id, privacy) = await youTube.UploadAsync(token, meta, new StreamContent(file, 256 * 1024), bytes, u.ContentType, ct);
            (publication.Succeeded, publication.ExternalId, publication.CheckedAt, publication.ScheduledAt) = (true, id, Now, publishAt);
            publication.Url = UploadRules.IsShort(u) ? YouTubeRules.ShortUrl(id) : $"https://youtu.be/{id}";
            publication.SeeOnYouTube(privacy ?? meta.Privacy, null, null, Now);
        }
        account.LastUsedAt = Now;

        // The video is up: from here on a problem is a note, never a failed upload.
        if (u.ThumbnailKey is { } key)
            await TryAsync("Thumbnail not set", async () =>
            {
                await youTube.SetThumbnailAsync(token, publication.ExternalId!, await storage.GetAsync(key, ct), "image/jpeg", ct);
                publication.ThumbnailSet = true;
            });
        if (u.PlaylistId is { } playlist)
        {
            if (!YouTubeOptions.CanManage(account.Scopes)) notes.Add("Not added to the playlist: reconnect YouTube in Settings to allow playlists.");
            else await TryAsync("Not added to the playlist", async () =>
            {
                await youTube.AddToPlaylistAsync(token, playlist, publication.ExternalId!, ct);
                publication.PlaylistId = playlist;
            });
        }

        async Task TryAsync(string what, Func<Task> work)
        {
            try { await work(); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ProviderException) { notes.Add($"{what}: {ex.Message}"); }
        }
    }

    private async Task TellAsync(Upload u, ContentChannel channel, Publication p, List<string> notes, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        var zone = await db.Workspaces.Where(w => w.Id == u.WorkspaceId).Select(w => new { w.Name, w.Timezone }).SingleAsync(ct);
        var name = UploadService.Name(channel);
        var state = p.ScheduledAt is { } at && p.Privacy == "private" ? $"private now, public {TopicCards.WhenText(at, zone.Timezone)}" : p.Privacy ?? "";
        var text = p.Succeeded
            ? $"{(channel == ContentChannel.YouTube ? "▶️" : "📸")} <b>Your video is on {name}</b> ({state})\n<i>{WebUtility.HtmlEncode(UploadService.Label(u))}</i> · {WebUtility.HtmlEncode(zone.Name)}\n{p.Url}"
              + (notes.Count > 0 ? "\n⚠️ " + WebUtility.HtmlEncode(string.Join(" ", notes)) : "")
            : $"⚠️ <b>{name} refused your video</b>\n<i>{WebUtility.HtmlEncode(UploadService.Label(u))}</i> · {WebUtility.HtmlEncode(zone.Name)}\n{WebUtility.HtmlEncode(p.Error ?? "")}\nOpen Uploads to try again.";
        try { await telegram.SendMessageAsync(telegram.OwnerChatId, text, null, ct); }
        catch (HttpRequestException ex) { log.LogWarning("Telegram upload note failed: {Message}", ex.Message); }
    }
}
