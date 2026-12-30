using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Content;

/// <summary>
/// The whole way from topic to published on the phone, in three taps: Pick the topic; approve the text (LinkedIn gets the next free day,
/// and Echo makes the video when the topic suits one); approve the video (YouTube and Instagram get the next free evening).
/// Every step is the same code the Studio uses, so every check there holds here too.
/// </summary>
public sealed class PhoneApproval(SignalDeskDbContext db, ContentPackService packs, ScheduleService schedules, RenderService renders, TelegramClient telegram,
    IOptions<ContentOptions> options, TimeProvider clock, ILogger<PhoneApproval> log)
{
    private static readonly ContentChannel[] Video = [ContentChannel.YouTube, ContentChannel.Instagram];
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>The second tap. <paramref name="video"/> null = as the final editor advised.</summary>
    public async Task<string> ApproveTextAsync(ContentPack pack, bool? video, string actor, CancellationToken ct)
    {
        if (pack.Status == PackStatus.ReadyToPublish) return "Already approved.";
        var w = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == pack.WorkspaceId, ct);
        // Drafts only and fictional workspaces record the approval; there is nothing to schedule.
        if (w.PermissionLevel == PermissionLevel.L1 || w.Kind == WorkspaceKind.Fictional) return (await packs.ApproveAsync(pack, actor, "telegram", null, ct)).Message;
        if (await packs.HoldReasonAsync(pack, ct) is { } hold) return hold;

        var at = await PostingSlots.NextAsync(db, w, [ContentChannel.LinkedIn], options.Value.LinkedInAt, Now, pack.Id, ct);
        var post = await schedules.ScheduleAsync(pack, new ScheduleRequest("linkedin", at, null, null), actor, null, ct);
        if (!post.Ok) return post.Message;
        var said = $"LinkedIn: {TopicCards.WhenText(at, w.Timezone)}.";
        if (!(video ?? ContentPackService.SuggestsShort(pack))) return said;

        // Refused before any credits are spent: a video whose texts have a problem couldn't be approved afterwards.
        var made = ContentPackService.VideoTextProblem(pack) is { } problem ? new RenderResult(false, problem) : await renders.QueueAsync(pack, actor, null, ct);
        await TellAsync(made.Ok
            ? "🎬 Echo is making the video. It comes here in a few minutes, and nothing goes to YouTube or Instagram before you approve it."
            : $"🎬 The LinkedIn post is scheduled, but the video can't be made: {E(made.Message)} Then press Render video in the Studio; the finished video comes here.\n{E(packs.WebLink(pack))}", ct);
        return said + (made.Ok ? " Making the video." : " No video: see below.");
    }

    /// <summary>Takes back the LinkedIn post that the second tap scheduled.</summary>
    public async Task<string> CancelTextAsync(ContentPack pack, string actor, CancellationToken ct)
    {
        var row = (await schedules.OpenAsync(pack.Id, ct)).FirstOrDefault(s => s.Channel == ContentChannel.LinkedIn);
        return row is null ? "Nothing is scheduled for LinkedIn." : (await schedules.CancelAsync(pack, row.Id, actor, null, ct)).Message;
    }

    /// <summary>A finished video goes to the phone, with the texts it will be posted with.</summary>
    public async Task<bool> SendVideoAsync(Guid compositionId, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return false;
        var c = await db.Compositions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == compositionId && x.Status == RenderStatus.Ready, ct);
        var pack = c is null ? null : await packs.FindAsync(c.PackId, ct);
        if (c?.Url is null || pack?.SentAt is null || pack.Status == PackStatus.Discarded) return false;
        var w = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == pack.WorkspaceId, ct);
        if (w.Kind == WorkspaceKind.Fictional) return false;
        // Telegram fetches files up to 20 MB by itself; a bigger one is a link.
        try { await telegram.SendVideoAsync(telegram.OwnerChatId, c.Url, ct); }
        catch (HttpRequestException ex) { log.LogInformation("Video {CompositionId} goes to Telegram as a link: {Message}", c.Id, ex.Message); }
        try
        {
            var (check, _) = await packs.VideoCheckAsync(pack, ct);
            var hold = check.Decision == PublishDecision.Publish ? await packs.HoldReasonAsync(pack, ct) : check.Reason;
            var at = hold is null ? await PostingSlots.NextAsync(db, w, Video, options.Value.ShortAt, Now, pack.Id, ct) : (DateTime?)null;
            await telegram.SendMessageAsync(telegram.OwnerChatId, await TextAsync(pack, c, w, hold is null ? null : $"⚠️ {E(hold)}", ct),
                PackCards.VideoButtons(c.Id, at is { } t ? TopicCards.WhenText(t, w.Timezone) : null), ct);
            return true;
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning("Video {CompositionId} not sent to Telegram: {Message}", c.Id, ex.Message);
            return false;
        }
    }

    /// <summary>A tap under the video: the third tap of the three, or its undo.</summary>
    public async Task<string> VideoTapAsync(string action, Guid compositionId, long? messageId, string actor, CancellationToken ct)
    {
        var c = await db.Compositions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == compositionId, ct);
        var pack = c is null ? null : await packs.FindAsync(c.PackId, ct);
        if (c is null || pack is null) return "This video is no longer available.";
        var w = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == pack.WorkspaceId, ct);
        var waiting = (await schedules.OpenAsync(pack.Id, ct)).Where(s => Video.Contains(s.Channel)).ToList();

        if (action == PackCards.VideoCancel)
        {
            var kept = new List<string>();
            foreach (var s in waiting)
                if (await schedules.CancelAsync(pack, s.Id, actor, null, ct) is { Ok: false } r) kept.Add($"{s.Channel}: {r.Message}");
            var again = await PostingSlots.NextAsync(db, w, Video, options.Value.ShortAt, Now, pack.Id, ct);
            await ShowAsync(messageId, pack, c, w, kept.Count == 0 ? "↩️ Cancelled: nothing goes to YouTube or Instagram." : $"⚠️ {E(string.Join(" ", kept))}",
                PackCards.VideoButtons(c.Id, TopicCards.WhenText(again, w.Timezone)), ct);
            return kept.Count == 0 ? "Cancelled." : "Not everything could be cancelled.";
        }
        if (action == PackCards.VideoNo)
        {
            if (waiting.Count > 0) return "It is scheduled: cancel it first.";
            await ShowAsync(messageId, pack, c, w, "🗑 Not used. It stays in the Studio.", null, ct);
            return "Not used.";
        }

        // The owner approves what they have just watched, never a newer video they haven't seen.
        var (_, latest) = await packs.VideoCheckAsync(pack, ct);
        if (latest is not null && latest.Id != c.Id) return "There is a newer video of this topic: use the message below it.";
        if (waiting.Count > 0) return "Already scheduled.";
        if (await packs.HoldReasonAsync(pack, ct) is { } hold) return hold;
        var approved = await packs.ApproveVideoAsync(pack, actor, "telegram", null, ct);
        if (!approved.Ok) return approved.Message;
        var at = await PostingSlots.NextAsync(db, w, Video, options.Value.ShortAt, Now, pack.Id, ct);
        var (done, problems) = (new List<string>(), new List<string>());
        foreach (var (channel, name) in new[] { ("youtube", "YouTube"), ("instagram", "Instagram") })
        {
            var r = await schedules.ScheduleAsync(pack, new ScheduleRequest(channel, at, channel == "youtube" ? "public" : null, null), actor, null, ct);
            if (r.Ok) done.Add(name); else problems.Add($"{name}: {r.Message}");
        }
        var when = TopicCards.WhenText(at, w.Timezone);
        var footer = (done.Count > 0 ? $"📅 <b>Scheduled:</b> {string.Join(" and ", done)} at {E(when)}, public." : "") + (problems.Count > 0 ? $"\n⚠️ {E(string.Join(" ", problems))}" : "");
        await ShowAsync(messageId, pack, c, w, footer.Trim(), done.Count > 0 ? PackCards.VideoUndo(c.Id) : PackCards.VideoButtons(c.Id, when), ct);
        return done.Count > 0 ? $"{string.Join(" and ", done)}: {when}." : string.Join(" ", problems);
    }

    private async Task<string> TextAsync(ContentPack pack, Composition c, Workspace w, string? footer, CancellationToken ct)
    {
        var title = await db.Topics.Where(t => t.Id == pack.TopicId).Select(t => t.Title).SingleAsync(ct);
        var (yt, ig) = (ContentPackService.Current(pack, ContentChannel.YouTube), ContentPackService.Current(pack, ContentChannel.Instagram));
        var sb = new StringBuilder($"🎬 <b>{E(w.Name)}</b> — the Short is ready ({c.DurationSeconds:0} s)\n<i>{E(title)}</i>\n<a href=\"{E(c.Url ?? "")}\">Open the video</a>\n");
        if (yt is not null) sb.Append($"\n<b>YouTube:</b> {E(yt.Title)}\n{E(Cut(yt.Body, 700))}\n");
        if (ig is not null) sb.Append($"\n<b>Instagram:</b> {E(Cut(ig.Body, 700))}\n");
        if (yt is { Comment.Length: > 0 }) sb.Append($"\n<b>Comment to pin:</b> {E(Cut(yt.Comment, 300))}\n");
        if (footer is not null) sb.Append('\n').Append(footer).Append('\n');
        sb.Append("\n✏️ Change something: ").Append(E(packs.WebLink(pack)));
        return sb.ToString();
    }

    private async Task ShowAsync(long? messageId, ContentPack pack, Composition c, Workspace w, string footer, IReadOnlyList<IReadOnlyList<InlineButton>>? buttons, CancellationToken ct)
    {
        if (messageId is null || !telegram.IsConfigured) return;
        try { await telegram.EditMessageAsync(telegram.OwnerChatId, messageId.Value, await TextAsync(pack, c, w, footer, ct), buttons, ct); }
        catch (HttpRequestException ex) { log.LogWarning("Video message not updated: {Message}", ex.Message); }
    }

    private async Task TellAsync(string html, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        try { await telegram.SendMessageAsync(telegram.OwnerChatId, html, null, ct); }
        catch (HttpRequestException ex) { log.LogWarning("Telegram note not sent: {Message}", ex.Message); }
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    private static string E(string s) => WebUtility.HtmlEncode(s);
}
