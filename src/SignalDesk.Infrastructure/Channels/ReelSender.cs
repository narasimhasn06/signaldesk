using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;

namespace SignalDesk.Infrastructure.Channels;

/// <summary>Meta's four steps for a Reel: the allowance, a container, waiting until it is processed, publishing. Used for packs and own videos.</summary>
public sealed class ReelSender(InstagramClient instagram, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Publishes the Reel and fills in the publication; returns a note when only the link could not be read.</summary>
    public async Task<string?> SendAsync(ChannelConnection account, string token, InstagramReel reel, Publication publication, CancellationToken ct)
    {
        var ig = account.AccountId;
        var limit = await instagram.PublishingLimitAsync(token, ig, ct);
        if (InstagramRules.Remaining(limit.Used, limit.Total) == 0)
            throw new HttpRequestException($"Instagram's limit of {limit.Total} API posts in 24 hours is reached. Try again later.");
        var container = await instagram.CreateReelAsync(token, ig, reel, ct);
        publication.CommentId = container; // the container id, for support questions
        await WaitAsync(token, container, ct);
        var mediaId = await instagram.PublishAsync(token, ig, container, ct);
        publication.Succeeded = true;
        publication.ExternalId = mediaId;
        publication.Privacy = "public";
        publication.ThumbnailSet = reel.CoverUrl is not null;
        publication.CheckedAt = Now;
        string? note = null;
        try { publication.Url = await instagram.PermalinkAsync(token, mediaId, ct); }
        catch (HttpRequestException ex) { note = $"Published, but the link could not be read ({ex.Message})."; }
        publication.Url ??= $"https://www.instagram.com/{account.AccountName.TrimStart('@')}/reels/";
        account.LastUsedAt = Now;
        return note;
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
}
