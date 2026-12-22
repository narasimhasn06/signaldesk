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
    ContentPackService packs, ContentQueue queue, IOptions<ContentOptions> content, IActivityLogger activity, ILogger<TelegramUpdateHandler> log)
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

    /// <summary>Day 5: Approve publishes (or stops at ready to publish), Edit sends the web link, Regenerate rewrites in the background.</summary>
    private async Task<string> PackTapAsync(string action, ContentPack pack, string actor, CancellationToken ct)
    {
        switch (action)
        {
            case PackCards.Approve:
                return (await packs.ApproveAsync(pack, actor, "telegram", null, ct)).Message;
            case PackCards.Edit:
                try { await telegram.SendMessageAsync(telegram.OwnerChatId, $"✏️ Edit the drafts here: {System.Net.WebUtility.HtmlEncode(packs.WebLink(pack))}", null, ct); }
                catch (HttpRequestException ex) { log.LogWarning(ex, "Telegram reply failed"); }
                return "Link sent below.";
            default:
                if (!ContentPackService.IsEditable(pack.Status) && pack.Status != PackStatus.Failed)
                    return pack.Status == PackStatus.Writing ? "Echo is already rewriting it." : "This pack can't be rewritten now.";
                if (content.Value.AutoBuildOnPick && queue.Enqueue(new ContentJob("regenerate", pack.Id, actor)))
                    return "Rewriting. The new draft replaces this message in about a minute.";
                return (await packs.RegenerateAsync(pack, actor, null, ct)).Message;
        }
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
        if (text.StartsWith("/start", StringComparison.Ordinal) || text.StartsWith("/help", StringComparison.Ordinal))
        {
            try
            {
                await telegram.SendMessageAsync(telegram.OwnerChatId,
                    "👋 Echo here. Topic cards arrive after the 06:30 IST shift. Tap <b>Pick</b>, <b>Skip</b> or <b>Combine</b> on a card; the picked topic comes back as a LinkedIn draft to <b>Approve</b>.", null, ct);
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
