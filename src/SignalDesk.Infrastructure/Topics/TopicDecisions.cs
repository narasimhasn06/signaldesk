using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Topics;

public sealed record DecisionResult(bool Ok, string Message, Topic? Topic = null);

/// <summary>
/// Pick, Skip and Combine, the same from the web page and from Telegram: change the status, write the activity log,
/// and update the Telegram card (its buttons go once the decision is made). Also sends a build's cards to Telegram.
/// </summary>
public sealed class TopicDecisions(SignalDeskDbContext db, TelegramClient telegram, IActivityLogger activity,
    IOptions<TopicsOptions> options, IOptions<ContentOptions> content, ContentQueue queue, TimeProvider clock, ILogger<TopicDecisions> log)
{
    public Task<DecisionResult> PickAsync(Topic t, string actor, string via, string? requestId, CancellationToken ct = default) =>
        DecideAsync(t, TopicStatus.Picked, ActivityActions.TopicPicked, actor, via, requestId, ct);

    public Task<DecisionResult> SkipAsync(Topic t, string actor, string via, string? requestId, CancellationToken ct = default) =>
        DecideAsync(t, TopicStatus.Skipped, ActivityActions.TopicSkipped, actor, via, requestId, ct);

    private async Task<DecisionResult> DecideAsync(Topic t, TopicStatus status, string action, string actor, string via,
        string? requestId, CancellationToken ct)
    {
        if (t.Status == status) return new(true, status == TopicStatus.Picked ? "Already picked." : "Already skipped.", t);
        if (t.Status == TopicStatus.Combined) return new(false, "This topic was merged into another card.", t);
        t.Status = status;
        t.DecidedAt = clock.GetUtcNow().UtcDateTime;
        t.DecidedBy = actor;
        t.DecidedVia = via;
        t.CombinePendingAt = null;
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(t.WorkspaceId, actor, action, new { topicId = t.Id, t.Title, via }, requestId, ct);
        await RefreshCardAsync(t, ct);
        // Day 5: the writer takes a minute, so it runs in the background; the pack shows on the Studio page (and Telegram).
        if (status == TopicStatus.Picked && content.Value.AutoBuildOnPick)
        {
            queue.Enqueue(new ContentJob("build", t.Id, actor));
            return new(true, "Picked. Echo is writing the content pack (about a minute).", t);
        }
        return new(true, status == TopicStatus.Picked ? "Picked." : "Skipped.", t);
    }

    /// <summary>Merges <paramref name="from"/> into <paramref name="into"/>: its news, sources and links move over.</summary>
    public async Task<DecisionResult> CombineAsync(Topic from, Topic into, string actor, string via, string? requestId, CancellationToken ct = default)
    {
        if (from.Id == into.Id) return new(false, "Pick two different cards to combine.");
        if (from.WorkspaceId != into.WorkspaceId) return new(false, "Those cards belong to different workspaces.");
        if (from.Status == TopicStatus.Combined || into.Status == TopicStatus.Combined) return new(false, "One of those cards was already merged.");

        await db.Entry(from).Collection(t => t.Sources).LoadAsync(ct);
        await db.Entry(into).Collection(t => t.Sources).LoadAsync(ct);
        foreach (var s in from.Sources.Where(s => into.Sources.All(x => x.NewsItemId != s.NewsItemId)).ToList())
            into.Sources.Add(new TopicSource { TopicId = into.Id, NewsItemId = s.NewsItemId });
        into.Links = [.. into.Links.Concat(from.Links).Distinct(StringComparer.OrdinalIgnoreCase).Take(3)];
        into.SourceNames = [.. into.SourceNames.Concat(from.SourceNames).Distinct(StringComparer.OrdinalIgnoreCase)];
        into.ItemCount = into.Sources.Count;
        if (from.NewestAt > into.NewestAt) into.NewestAt = from.NewestAt;
        into.CombinePendingAt = null;
        // The merged topic has more sources, so its fact sheet is made again when the pack is written.
        await db.Entry(into).Collection(t => t.Pages).LoadAsync(ct);
        db.TopicPages.RemoveRange(into.Pages);
        into.FactSheet = null;

        var now = clock.GetUtcNow().UtcDateTime;
        from.Status = TopicStatus.Combined;
        from.CombinedIntoId = into.Id;
        from.DecidedAt = now;
        from.DecidedBy = actor;
        from.DecidedVia = via;
        from.CombinePendingAt = null;
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(into.WorkspaceId, actor, ActivityActions.TopicCombined,
            new { from = from.Id, into = into.Id, fromTitle = from.Title, intoTitle = into.Title, via }, requestId, ct);
        await RefreshCardAsync(from, ct);
        await RefreshCardAsync(into, ct);
        return new(true, $"Merged into \"{into.Title}\".", into);
    }

    /// <summary>Telegram's two-tap Combine: the first tap marks a card, a tap on a second card merges the first into it.</summary>
    public async Task<DecisionResult> CombineTapAsync(Topic tapped, string actor, string? requestId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (tapped.CombinePendingAt is not null)
        {
            tapped.CombinePendingAt = null;
            await db.SaveChangesAsync(ct);
            return new(true, "Combine cancelled.", tapped);
        }
        var waitSince = now.AddMinutes(-options.Value.CombineWaitMinutes);
        var first = await db.Topics.Where(t => t.WorkspaceId == tapped.WorkspaceId && t.Id != tapped.Id &&
                                               t.CombinePendingAt != null && t.CombinePendingAt > waitSince &&
                                               (t.Status == TopicStatus.Card || t.Status == TopicStatus.Candidate || t.Status == TopicStatus.NeedsLook))
            .OrderByDescending(t => t.CombinePendingAt).FirstOrDefaultAsync(ct);
        if (first is not null) return await CombineAsync(first, tapped, actor, "telegram", requestId, ct);

        tapped.CombinePendingAt = now;
        await db.SaveChangesAsync(ct);
        return new(true, $"Now tap Combine on the card to merge this one into (within {options.Value.CombineWaitMinutes} min).", tapped);
    }

    /// <summary>Sends the cards that are not on Telegram yet, best first, after a header. Returns how many were sent.</summary>
    public async Task<int> SendCardsAsync(Workspace workspace, IReadOnlyList<Topic> cards, string? requestId, CancellationToken ct = default)
    {
        if (!telegram.IsConfigured) return 0;
        var unsent = cards.Where(c => c.SentAt is null && c.Status == TopicStatus.Card).OrderBy(c => c.Rank).ToList();
        if (unsent.Count == 0) return 0;

        var chat = telegram.OwnerChatId;
        var now = clock.GetUtcNow().UtcDateTime;
        await telegram.SendMessageAsync(chat, TopicCards.Header(workspace.Name, unsent.Count, TopicCards.Local(now, workspace.Timezone)), null, ct);
        var sent = 0;
        for (var i = 0; i < unsent.Count; i++)
        {
            var t = unsent[i];
            try
            {
                t.TelegramMessageId = await telegram.SendMessageAsync(chat, TopicCards.Card(t, i + 1), TopicCards.Buttons(t.Id), ct);
                t.SentAt = clock.GetUtcNow().UtcDateTime;
                sent++;
                await db.SaveChangesAsync(ct);
                await activity.LogAsync(workspace.Id, "echo", ActivityActions.TopicCardSent,
                    new { topicId = t.Id, t.Title, t.Score, position = i + 1, via = "telegram" }, requestId, ct);
            }
            catch (HttpRequestException ex)
            {
                log.LogWarning(ex, "Telegram card {TopicId} not sent", t.Id);
            }
        }
        return sent;
    }

    /// <summary>Tells the owner that no topic passed today, so an empty morning isn't mistaken for a broken one.</summary>
    public async Task SendNoneAsync(Workspace workspace, int needsLook, int read, int minTrust, string? requestId = null, CancellationToken ct = default)
    {
        await activity.LogAsync(workspace.Id, "echo", ActivityActions.TopicNonePassed, new { read, needsLook, minTrust }, requestId, ct);
        if (!telegram.IsConfigured) return;
        try { await telegram.SendMessageAsync(telegram.OwnerChatId, TopicCards.None(workspace.Name, needsLook, read, minTrust), null, ct); }
        catch (HttpRequestException ex) { log.LogWarning(ex, "Telegram \"no topics\" note not sent"); }
    }

    /// <summary>Brings the Telegram card in line with the topic: buttons while it waits, the decision once made.</summary>
    public async Task RefreshCardAsync(Topic t, CancellationToken ct = default)
    {
        if (t.TelegramMessageId is null || !telegram.IsConfigured) return;
        try
        {
            var tz = await db.Workspaces.Where(w => w.Id == t.WorkspaceId).Select(w => w.Timezone).SingleAsync(ct);
            var position = await db.Topics.CountAsync(x => x.ShiftId == t.ShiftId && x.SentAt != null && x.Rank < t.Rank, ct) + 1;
            var waiting = t.Status is TopicStatus.Card or TopicStatus.Candidate or TopicStatus.NeedsLook;
            var text = TopicCards.Card(t, position, waiting ? null : TopicCards.DecidedLine(t, tz));
            await telegram.EditMessageAsync(telegram.OwnerChatId, t.TelegramMessageId.Value, text, waiting ? TopicCards.Buttons(t.Id) : null, ct);
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning(ex, "Telegram card {TopicId} not updated", t.Id);
        }
    }
}
