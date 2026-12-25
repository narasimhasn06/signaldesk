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

    public static IReadOnlyList<IReadOnlyList<InlineButton>> Buttons(Guid packId) =>
    [
        [
            new InlineButton("✅ Approve", $"{Approve}:{packId:N}"),
            new InlineButton("✏️ Edit on web", $"{Edit}:{packId:N}"),
            new InlineButton("🔄 Regenerate", $"{Regenerate}:{packId:N}"),
        ],
    ];

    public static (string Action, Guid PackId)? ParseCallback(string? data)
    {
        if (string.IsNullOrEmpty(data)) return null;
        var parts = data.Split(':', 2);
        if (parts.Length != 2 || parts[0] is not (Approve or Edit or Regenerate) || !Guid.TryParseExact(parts[1], "N", out var id)) return null;
        return (parts[0], id);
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
