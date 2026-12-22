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
        PackStatus status, string? footer, string? warning = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"✍️ <b>{E(workspace)}</b> — LinkedIn draft\n<i>{E(topicTitle)}</i>\n\n");
        var body = linkedIn?.Body ?? "(no draft)";
        sb.Append(E(body.Length > 2800 ? body[..2790] + "…" : body)).Append("\n\n");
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
        if (footer is not null) sb.Append('\n').Append(footer);
        else if (status is PackStatus.AwaitingApproval or PackStatus.NeedsFixes)
            sb.Append("\n<b>Approve:</b> ").Append(E(check.Reason));
        var text = sb.ToString().TrimEnd();
        return text.Length <= 4000 ? text : text[..3990] + "…";
    }

    public static string PublishedLine(string url, DateTime local) =>
        $"🚀 <b>Published</b> at {local:HH:mm} — <a href=\"{E(url)}\">open the post</a>";

    public static string ReadyLine(string reason) => $"📦 <b>Approved, ready to publish.</b> {E(reason)}";

    public static string FailedLine(string error) => $"❌ <b>Publishing failed:</b> {E(Cut(error, 300))}";

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static string E(string s) => WebUtility.HtmlEncode(s);
}
