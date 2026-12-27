using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Channels;

/// <summary>
/// YouTube takes a Short's thumbnail at any time but only keeps one sent after the video is processed. So the picture waits here:
/// the scheduler asks YouTube whether it is done and then sends it. Used for Echo's Shorts and the owner's own videos.
/// </summary>
public sealed class ThumbnailFollowUp(SignalDeskDbContext db, YouTubeConnector access, YouTubeClient youTube, IMediaStorage storage, TelegramClient telegram,
    TimeProvider clock, ILogger<ThumbnailFollowUp> log)
{
    /// <summary>After this long the owner is told, and SignalDesk stops trying.</summary>
    public static readonly TimeSpan GiveUp = TimeSpan.FromHours(24);
    private static readonly TimeSpan Eager = TimeSpan.FromMinutes(30);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = Now;
        var rows = await db.Publications.Where(p => p.ThumbnailWaitingSince != null).OrderBy(p => p.ThumbnailWaitingSince).Take(20).ToListAsync(ct);
        var set = 0;
        foreach (var p in rows)
        {
            // Every tick in the first half hour, then every ten minutes.
            var waited = now - p.ThumbnailWaitingSince!.Value;
            if (waited > Eager && waited <= GiveUp && now.Minute % 10 != 0) continue;
            string? problem = null;
            try
            {
                if (await KeyAsync(p, ct) is not { } key) problem = "the picture is gone";
                else
                {
                    var (_, token) = await access.AccessAsync(p.WorkspaceId, ct);
                    var status = await youTube.ProcessingAsync(token, p.ExternalId!, ct);
                    if (status == "succeeded")
                    {
                        await youTube.SetThumbnailAsync(token, p.ExternalId!, await storage.GetAsync(key, ct), key.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg", ct);
                        (p.ThumbnailSet, p.ThumbnailWaitingSince) = (true, null);
                        await db.SaveChangesAsync(ct);
                        set++;
                        continue;
                    }
                    if (status is null) problem = "the video is no longer on YouTube";
                    else if (status is "failed" or "terminated") problem = "YouTube could not process the video";
                    else if (waited > GiveUp) problem = "YouTube was still processing the video after a day";
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested || ex is ProviderException)
            {
                log.LogWarning("Thumbnail for {VideoId} not set yet: {Message}", p.ExternalId, ex.Message);
                // A refusal stays a refusal; anything else is tried again.
                if (waited > GiveUp || ex is HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound } && !ex.Message.Contains("daily limit", StringComparison.Ordinal)) problem = ex.Message;
            }
            if (problem is null) continue;
            (p.ThumbnailSet, p.ThumbnailWaitingSince) = (false, null);
            await db.SaveChangesAsync(ct);
            await TellAsync(p, problem, ct);
        }
        return set;
    }

    private async Task<string?> KeyAsync(Publication p, CancellationToken ct)
    {
        if (p.UploadId is { } upload) return await db.Uploads.Where(u => u.Id == upload).Select(u => u.ThumbnailKey).SingleOrDefaultAsync(ct);
        var short_ = p.CompositionId is { } id ? await db.Compositions.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) : null;
        return short_ is null ? null : ThumbnailService.CurrentKey(short_);
    }

    private async Task TellAsync(Publication p, string problem, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        try { await telegram.SendMessageAsync(telegram.OwnerChatId, $"⚠️ <b>Thumbnail not set on YouTube</b>\n{WebUtility.HtmlEncode(problem)}\nSet it in YouTube Studio, or try again in SignalDesk.\n{p.Url}", null, ct); }
        catch (HttpRequestException ex) { log.LogWarning("Telegram thumbnail note failed: {Message}", ex.Message); }
    }
}
