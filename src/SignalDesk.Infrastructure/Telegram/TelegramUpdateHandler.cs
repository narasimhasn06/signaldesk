using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Domain;
using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Topics;

namespace SignalDesk.Infrastructure.Telegram;

public enum UpdateOutcome { Ignored, Handled, Rejected }

/// <summary>
/// One Telegram update (from the webhook or from polling). Only the owner's chat id may act: anything from another
/// chat is refused and written to the activity log with that chat's id.
/// </summary>
public sealed class TelegramUpdateHandler(SignalDeskDbContext db, TelegramClient telegram, TopicDecisions decisions,
    ContentPackService packs, ContentQueue queue, IOptions<ContentOptions> content, PhoneApproval phone, IActivityLogger activity, ILogger<TelegramUpdateHandler> log)
{
    public async Task<UpdateOutcome> HandleAsync(JsonElement update, CancellationToken ct = default)
    {
        if (update.TryGetProperty("callback_query", out var cb)) return await CallbackAsync(cb, ct);
        if (update.TryGetProperty("message", out var msg)) return await MessageAsync(msg, ct);
        return UpdateOutcome.Ignored;
    }

    private async Task<UpdateOutcome> CallbackAsync(JsonElement cb, CancellationToken ct)
    {
        var callbackId = Str(cb, "id") ?? "";
        var from = cb.TryGetProperty("from", out var f) ? f : default;
        var fromId = Id(from);
        var data = Str(cb, "data");
        var parsed = TopicCards.ParseCallback(data);
        var packTap = parsed is null ? PackCards.ParseCallback(data) : null;
        var topic = parsed is null ? null : await db.Topics.SingleOrDefaultAsync(t => t.Id == parsed.Value.TopicId, ct);
        var pack = packTap is null ? null : await packs.FindAsync(packTap.Value.PackId, ct);

        if (!IsOwner(fromId))
        {
            await RejectAsync(topic?.WorkspaceId ?? pack?.WorkspaceId, fromId, Str(from, "username"), "callback", data, ct);
            await TryAnswerAsync(callbackId, "Only the owner of this bot can do that.", ct);
            return UpdateOutcome.Rejected;
        }
        var actor = $"telegram:{fromId}";
        if (packTap is not null)
        {
            await TryAnswerAsync(callbackId, pack is null ? "This draft is no longer available." : await PackTapAsync(packTap.Value.Action, pack, actor, ct), ct);
            return UpdateOutcome.Handled;
        }
        if (PackCards.ParseVideoCallback(data) is { } video)
        {
            long? message = cb.TryGetProperty("message", out var m) && m.TryGetProperty("message_id", out var mid) && mid.TryGetInt64(out var n) ? n : null;
            await TryAnswerAsync(callbackId, await phone.VideoTapAsync(video.Action, video.CompositionId, message, actor, ct), ct);
            return UpdateOutcome.Handled;
        }
        if (topic is null)
        {
            await TryAnswerAsync(callbackId, "This card is no longer available.", ct);
            return UpdateOutcome.Handled;
        }

        var result = parsed!.Value.Action switch
        {
            TopicCards.Pick => await decisions.PickAsync(topic, actor, "telegram", null, ct),
            TopicCards.Skip => await decisions.SkipAsync(topic, actor, "telegram", null, ct),
            _ => await decisions.CombineTapAsync(topic, actor, null, ct),
        };
        await TryAnswerAsync(callbackId, result.Message, ct);
        return UpdateOutcome.Handled;
    }

    /// <summary>Approve gives the post the next free day (Post now publishes it at once), Edit sends the web link, Regenerate rewrites in the background.</summary>
    private async Task<string> PackTapAsync(string action, ContentPack pack, string actor, CancellationToken ct)
    {
        switch (action)
        {
            case PackCards.Approve:
                return await phone.ApproveTextAsync(pack, null, actor, ct);
            case PackCards.TextOnly:
                return await phone.ApproveTextAsync(pack, false, actor, ct);
            case PackCards.WithVideo:
                return await phone.ApproveTextAsync(pack, true, actor, ct);
            case PackCards.Cancel:
                return await phone.CancelTextAsync(pack, actor, ct);
            case PackCards.Discard:
                return (await packs.DiscardAsync(pack, actor, null, ct)).Message;
            case PackCards.Restore:
                return (await packs.BringBackAsync(pack, actor, null, ct)).Message;
            case PackCards.PostNow:
                return (await packs.ApproveAsync(pack, actor, "telegram", null, ct)).Message;
            case PackCards.Edit:
                try { await telegram.SendMessageAsync(telegram.OwnerChatId, $"✏️ Edit the drafts here: {System.Net.WebUtility.HtmlEncode(packs.WebLink(pack))}", null, ct); }
                catch (HttpRequestException ex) { log.LogWarning(ex, "Telegram reply failed"); }
                return "Link sent below.";
            default:
                if (!ContentPackService.IsEditable(pack.Status) && pack.Status != PackStatus.Failed)
                    return pack.Status == PackStatus.Writing ? "Echo is already rewriting it." : "This pack can't be rewritten now.";
                // Day 8: ask what should change; the owner's reply carries the instruction.
                if (!telegram.IsConfigured) return "Telegram is not set up.";
                var title = await db.Topics.Where(t => t.Id == pack.TopicId).Select(t => t.Title).SingleAsync(ct);
                try { await telegram.SendForceReplyAsync(telegram.OwnerChatId, PackCards.RewritePrompt(pack.Id, title), "e.g. shorter hook", ct); }
                catch (HttpRequestException ex) { log.LogWarning(ex, "Telegram rewrite prompt failed"); return "Couldn't ask for an instruction: try again."; }
                return "Reply to the question below with what should change.";
        }
    }

    /// <summary>Day 8: the owner's reply to a rewrite question: rewrite the LinkedIn draft with it, or the whole pack for "all".</summary>
    private async Task<UpdateOutcome> RewriteReplyAsync(Guid packId, string instruction, string actor, CancellationToken ct)
    {
        var pack = await packs.FindAsync(packId, ct);
        if (pack is null) { await TrySendAsync("That draft is no longer available.", ct); return UpdateOutcome.Handled; }
        var all = instruction.Trim().Equals("all", StringComparison.OrdinalIgnoreCase);
        if (content.Value.AutoBuildOnPick && queue.Enqueue(new ContentJob(all ? "regenerate" : "rewrite", pack.Id, actor, all ? null : instruction)))
        {
            await TrySendAsync(all ? "🔄 Rewriting the whole pack. The draft message updates in about a minute." : "🔄 Rewriting the LinkedIn draft. The draft message updates in a few seconds.", ct);
            return UpdateOutcome.Handled;
        }
        var result = all ? await packs.RegenerateAsync(pack, actor, null, ct)
            : await packs.RewriteDraftAsync(pack, ContentChannel.LinkedIn, instruction, actor, null, ct);
        await TrySendAsync((result.Ok ? "✅ " : "⚠️ ") + result.Message, ct);
        return UpdateOutcome.Handled;
    }

    private async Task TrySendAsync(string text, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        try { await telegram.SendClosingReplyAsync(telegram.OwnerChatId, System.Net.WebUtility.HtmlEncode(text), ct); }
        catch (HttpRequestException ex) { log.LogWarning(ex, "Telegram reply failed"); }
    }

    private async Task<UpdateOutcome> MessageAsync(JsonElement msg, CancellationToken ct)
    {
        var from = msg.TryGetProperty("from", out var f) ? f : default;
        var fromId = Id(from);
        var text = Str(msg, "text") ?? "";
        if (!IsOwner(fromId))
        {
            await RejectAsync(null, fromId, Str(from, "username"), "message", text.Length > 40 ? text[..40] : text, ct);
            return UpdateOutcome.Rejected;
        }
        var replyTo = msg.TryGetProperty("reply_to_message", out var r) ? Str(r, "text") : null;
        if (PackCards.ParseReplyTag(replyTo) is Guid packId && text.Trim().Length > 0)
            return await RewriteReplyAsync(packId, text.Trim(), $"telegram:{fromId}", ct);
        if (text.StartsWith("/start", StringComparison.Ordinal) || text.StartsWith("/help", StringComparison.Ordinal))
        {
            try
            {
                await telegram.SendMessageAsync(telegram.OwnerChatId,
                    "👋 Echo here. Topic cards arrive after the 06:30 IST shift. Tap <b>Pick</b>, <b>Skip</b> or <b>Combine</b> on a card; the picked topic comes back as a draft to <b>Approve</b>, and when it suits a Short, the finished video comes here too.", null, ct);
            }
            catch (HttpRequestException ex) { log.LogWarning(ex, "Telegram reply failed"); }
            return UpdateOutcome.Handled;
        }
        return UpdateOutcome.Ignored;
    }

    private bool IsOwner(string? fromId) =>
        !string.IsNullOrEmpty(fromId) && !string.IsNullOrWhiteSpace(telegram.OwnerChatId) && fromId == telegram.OwnerChatId;

    private Task RejectAsync(Guid? workspaceId, string? fromId, string? username, string kind, string? data, CancellationToken ct)
    {
        log.LogWarning("Telegram {Kind} from chat {ChatId} refused (not the owner)", kind, fromId);
        return activity.LogAsync(workspaceId, $"telegram:{fromId ?? "unknown"}", ActivityActions.TelegramRejected,
            new { chatId = fromId, username, kind, data }, null, ct);
    }

    private async Task TryAnswerAsync(string callbackId, string text, CancellationToken ct)
    {
        if (callbackId.Length == 0 || !telegram.IsConfigured) return;
        try { await telegram.AnswerCallbackAsync(callbackId, text.Length > 190 ? text[..190] : text, ct); }
        catch (HttpRequestException ex) { log.LogWarning(ex, "answerCallbackQuery failed"); }
    }

    private static string? Id(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("id", out var id)
            ? id.ValueKind == JsonValueKind.Number ? id.GetRawText() : id.GetString()
            : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
