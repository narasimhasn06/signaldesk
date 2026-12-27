using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Content;

/// <summary>
/// Hands the owner the comment to pin once a Short or Reel can be watched. YouTube's and Instagram's APIs have no way to pin a
/// comment, so the owner posts and pins it; Echo writes it, checks its facts and sends it at the right moment.
/// </summary>
public sealed class PinnedComment(SignalDeskDbContext db, TelegramClient telegram, ILogger<PinnedComment> log)
{
    public async Task SendAsync(Publication p, CancellationToken ct = default)
    {
        if (!telegram.IsConfigured || !p.Succeeded || p.Channel is not (ContentChannel.YouTube or ContentChannel.Instagram)) return;
        var text = p.UploadId is { } own ? await db.Uploads.AsNoTracking().Where(u => u.Id == own).Select(u => u.PinnedComment).FirstOrDefaultAsync(ct)
            : await db.Drafts.AsNoTracking().Where(d => d.PackId == p.PackId && d.Channel == p.Channel && d.IsCurrent)
            .Select(d => d.Comment).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(text)) return;
        try { await telegram.SendMessageAsync(telegram.OwnerChatId, Message(p.Channel, text, p.Url), null, ct); }
        catch (HttpRequestException ex) { log.LogWarning("Telegram pinned-comment note failed: {Message}", ex.Message); }
    }

    public static string Message(ContentChannel channel, string comment, string? url)
    {
        var (name, how) = channel == ContentChannel.YouTube
            ? ("YouTube", "Tap the text to copy it, post it under the video, then ⋮ → Pin.")
            : ("Instagram", "Tap the text to copy it, post it under the Reel, then press and hold it and tap the pin.");
        return $"📌 <b>Comment to pin on {name}</b>\n<code>{WebUtility.HtmlEncode(comment)}</code>\n\n{how}\n{url}";
    }
}
