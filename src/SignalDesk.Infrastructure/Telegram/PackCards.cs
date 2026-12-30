using System.Net;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;

namespace SignalDesk.Infrastructure.Telegram;

/// <summary>How a content pack's LinkedIn draft looks in Telegram, with Approve / Edit on web / Regenerate.</summary>
public static class PackCards
{
    public const string Approve = "pa";
    public const string Edit = "pe";
    public const string Regenerate = "pr";

    public const string PostNow = "pn";
    public const string TextOnly = "pl";
    public const string WithVideo = "pv";
    public const string Cancel = "pc";
    public const string Discard = "pd";
    public const string Restore = "pb";
    public const string VideoYes = "va";
    public const string VideoNo = "vn";
    public const string VideoCancel = "vc";

    /// <summary>
    /// Under a draft. The first button is the usual way: the next free day, with the video when the topic suits one. The second row is the
    /// other way round; <paramref name="video"/> null = no video is possible now, so none is offered. A pack that Echo advises against has no approve button at all.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<InlineButton>> Buttons(Guid packId, bool canApprove = true, string? slot = null, bool? video = false)
    {
        InlineButton B(string text, string action) => new(text, $"{action}:{packId:N}");
        var rows = new List<IReadOnlyList<InlineButton>>();
        if (canApprove && slot is null) rows.Add([B("✅ Approve", Approve)]);
        else if (canApprove)
        {
            rows.Add([B($"✅ Approve · {slot}{(video == true ? " + video" : "")}", Approve)]);
            var now = B("🚀 Post now", PostNow);
            rows.Add(video switch { true => [B("📝 Without video", TextOnly), now], false => [B("🎬 With video", WithVideo), now], _ => [now] });
        }
        rows.Add([B("✏️ Edit on web", Edit), B("🔄 Rewrite", Regenerate)]);
        rows.Add([B("🗑 Discard", Discard)]);
        return rows;
    }

    public static IReadOnlyList<IReadOnlyList<InlineButton>> TextUndo(Guid packId) => [[new InlineButton("↩️ Cancel this post", $"{Cancel}:{packId:N}")]];

    public static IReadOnlyList<IReadOnlyList<InlineButton>> BringBack(Guid packId) => [[new InlineButton("↩️ Bring it back", $"{Restore}:{packId:N}")]];

    /// <summary>Under a finished video; without a slot it can only be put aside.</summary>
    public static IReadOnlyList<IReadOnlyList<InlineButton>> VideoButtons(Guid compositionId, string? slot) => slot is null
        ? [[new InlineButton("🗑 Don't use it", $"{VideoNo}:{compositionId:N}")]]
        : [[new InlineButton($"✅ Approve video · {slot}", $"{VideoYes}:{compositionId:N}")], [new InlineButton("🗑 Don't use it", $"{VideoNo}:{compositionId:N}")]];

    public static IReadOnlyList<IReadOnlyList<InlineButton>> VideoUndo(Guid compositionId) => [[new InlineButton("↩️ Cancel the video posts", $"{VideoCancel}:{compositionId:N}")]];

    public static (string Action, Guid PackId)? ParseCallback(string? data) => Parse(data, [Approve, Edit, Regenerate, PostNow, TextOnly, WithVideo, Cancel, Discard, Restore]);

    public static (string Action, Guid CompositionId)? ParseVideoCallback(string? data) => Parse(data, [VideoYes, VideoNo, VideoCancel]);

    private static (string Action, Guid Id)? Parse(string? data, string[] actions)
    {
        if (string.IsNullOrEmpty(data)) return null;
        var parts = data.Split(':', 2);
        return parts.Length == 2 && actions.Contains(parts[0]) && Guid.TryParseExact(parts[1], "N", out var id) ? (parts[0], id) : null;
    }

    /// <summary>The draft, what the fact-check found, and what Approve will do. <paramref name="footer"/> replaces the buttons once decided.</summary>
    public static string Message(string workspace, string topicTitle, Draft? linkedIn, IReadOnlyList<ContentClaim> claims, PublishCheck check,
        PackStatus status, string? footer, string? warning = null, string? studioLink = null,
        Content.PackSignal? signal = null)
    {
        var sb = new System.Text.StringBuilder();
        if (signal is { Ready: true }) sb.Append($"✅ <b>Ready</b> — every claim is backed{(signal.Trust is { } t ? $", trust {t}" : "")}.\n\n");
        else if (signal is not null)
        {
            sb.Append("⚠️ <b>Check this</b> before you approve:\n");
            foreach (var r in signal.Reasons.Take(5)) sb.Append("• ").Append(E(Cut(r, 260))).Append('\n');
            if (signal.Reasons.Count > 5) sb.Append($"…and {signal.Reasons.Count - 5} more in the Studio.\n");
            sb.Append('\n');
        }
        sb.Append($"✍️ <b>{E(workspace)}</b> — LinkedIn draft\n<i>{E(topicTitle)}</i>\n\n");
        var body = linkedIn?.Body ?? "(no draft)";
        sb.Append(E(body.Length > 2200 ? body[..2190] + "…" : body)).Append("\n\n");
        if (linkedIn is not null && linkedIn.Comment.Length > 0) sb.Append("<b>First comment:</b> ").Append(E(linkedIn.Comment)).Append("\n\n");

        var unsupported = claims.Where(c => c.Verdict == ClaimVerdict.Unsupported).ToList();
        var supported = claims.Count - unsupported.Count;
        if (unsupported.Count == 0) sb.Append($"✅ {supported} claim{(supported == 1 ? "" : "s")} checked against the sources.\n");
        else
        {
            sb.Append($"⚠️ <b>{unsupported.Count} claim{(unsupported.Count == 1 ? "" : "s")} without a source</b> (fix on the web):\n");
            foreach (var c in unsupported.Take(4)) sb.Append("• ").Append(E(Cut(c.Text, 120))).Append(" — <i>").Append(E(c.Reason)).Append("</i>\n");
        }
        if (warning is not null) sb.Append("⏳ ").Append(E(warning)).Append('\n');
        if (studioLink is not null) sb.Append("🔗 Review the whole pack in the Studio: ").Append(E(studioLink)).Append('\n');
        if (footer is not null) sb.Append('\n').Append(footer);
        else if (status is PackStatus.AwaitingApproval or PackStatus.NeedsFixes)
            sb.Append("\n<b>Approve:</b> ").Append(E(check.Reason));
        var text = sb.ToString().TrimEnd();
        return text.Length <= 4000 ? text : text[..3990] + "…";
    }

    /// <summary>Day 8: tag that ties an instruction reply to its pack ("#pack:0f3a…"); Telegram keeps it in reply_to_message.</summary>
    public const string ReplyTag = "#pack:";

    public static string RewritePrompt(Guid packId, string topicTitle) =>
        $"🔄 <b>What should change in the LinkedIn draft?</b>\n<i>{E(topicTitle)}</i>\n\n"
        + "Reply to this message with an instruction, for example <i>shorter hook</i>, <i>more technical</i> or <i>end with a question about cost</i>. "
        + $"Reply <b>all</b> to rewrite the whole pack.\n\n{ReplyTag}{packId:N}";

    /// <summary>The pack a reply is about, from the tag in the message it replies to.</summary>
    public static Guid? ParseReplyTag(string? repliedText)
    {
        if (string.IsNullOrEmpty(repliedText)) return null;
        var i = repliedText.LastIndexOf(ReplyTag, StringComparison.Ordinal);
        if (i < 0 || repliedText.Length < i + ReplyTag.Length + 32) return null;
        return Guid.TryParseExact(repliedText.Substring(i + ReplyTag.Length, 32), "N", out var id) ? id : null;
    }

    public static string PublishedLine(string url, DateTime local) =>
        $"🚀 <b>Published</b> at {local:HH:mm} — <a href=\"{E(url)}\">open the post</a>";

    public static string ReadyLine(string reason) => $"📦 <b>Approved, ready to publish.</b> {E(reason)}";

    public static string FailedLine(string error) => $"❌ <b>Publishing failed:</b> {E(Cut(error, 300))}";

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static string E(string s) => WebUtility.HtmlEncode(s);
}
