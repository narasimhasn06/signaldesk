using System.Net;
using SignalDesk.Core.Domain;

namespace SignalDesk.Infrastructure.Telegram;

/// <summary>How a topic card looks in Telegram (HTML) and which buttons it carries.</summary>
public static class TopicCards
{
    public const string Pick = "tp";
    public const string Skip = "ts";
    public const string Combine = "tc";

    public static IReadOnlyList<IReadOnlyList<InlineButton>> Buttons(Guid topicId) =>
    [
        [
            new InlineButton("✅ Pick", $"{Pick}:{topicId:N}"),
            new InlineButton("⏭ Skip", $"{Skip}:{topicId:N}"),
            new InlineButton("🔗 Combine", $"{Combine}:{topicId:N}"),
        ],
    ];

    public static (string Action, Guid TopicId)? ParseCallback(string? data)
    {
        if (string.IsNullOrEmpty(data)) return null;
        var parts = data.Split(':', 2);
        if (parts.Length != 2 || parts[0] is not (Pick or Skip or Combine) || !Guid.TryParseExact(parts[1], "N", out var id)) return null;
        return (parts[0], id);
    }

    public static string Header(string workspace, int cards, DateTime localDate) =>
        $"🗞 <b>{E(workspace)}</b> — {cards} topic{(cards == 1 ? "" : "s")} from Echo's shift, {localDate:ddd d MMM}.\n" +
        "Tap <b>Pick</b> for the one to post, <b>Skip</b> for the rest. <b>Combine</b> on two cards merges them.";

    /// <summary>The card text; a decided topic gets its decision line instead of buttons.</summary>
    public static string Card(Topic t, int position, string? decidedLine = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"<b>#{position} · Score {t.Score}</b>\n<b>{E(t.Title)}</b>\n\n");
        if (t.WhatHappened.Length > 0) sb.Append(E(t.WhatHappened)).Append("\n\n");
        if (t.WhyItMatters.Length > 0) sb.Append("<b>Why it matters:</b> ").Append(E(t.WhyItMatters)).Append('\n');
        if (t.Angle.Length > 0) sb.Append("<b>Angle:</b> ").Append(E(t.Angle)).Append('\n');
        if (t.Links.Count > 0)
        {
            sb.Append("\n<b>Sources:</b> ");
            sb.AppendJoin(" · ", t.Links.Select(l => $"<a href=\"{E(l)}\">{E(Site(l))}</a>"));
            sb.Append('\n');
        }
        var reasons = Reasons(t);
        if (reasons.Length > 0) sb.Append("<i>").Append(E(reasons)).Append("</i>\n");
        if (decidedLine is not null) sb.Append('\n').Append(decidedLine);
        var text = sb.ToString().TrimEnd();
        return text.Length <= 4000 ? text : text[..3990] + "…";
    }

    public static string DecidedLine(Topic t, string timeZone) => t.Status switch
    {
        TopicStatus.Picked => $"✅ <b>Picked</b> {When(t.DecidedAt, timeZone)} via {E(t.DecidedVia ?? "?")}",
        TopicStatus.Skipped => $"⏭ <b>Skipped</b> {When(t.DecidedAt, timeZone)} via {E(t.DecidedVia ?? "?")}",
        TopicStatus.Combined => $"🔗 <b>Merged</b> into another card {When(t.DecidedAt, timeZone)}",
        _ => "",
    };

    /// <summary>"3 sources · 4 h ago · depth 4/5 · fits: agents, n8n" from the score breakdown.</summary>
    private static string Reasons(Topic t)
    {
        try
        {
            var parts = System.Text.Json.JsonSerializer.Deserialize<List<Core.Topics.ScorePart>>(t.Breakdown,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) ?? [];
            return string.Join(" · ", parts.Select(p => $"{p.Factor} {p.Points:0.#}/{p.Max}"));
        }
        catch (System.Text.Json.JsonException) { return ""; }
    }

    private static string When(DateTime? utc, string timeZone) =>
        utc is null ? "" : $"at {Local(utc.Value, timeZone):HH:mm}";

    public static DateTime Local(DateTime utc, string timeZone)
    {
        try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById(timeZone)); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return utc.AddHours(5.5); }
    }

    private static string Site(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.", StringComparison.Ordinal) ? u.Host[4..] : u.Host) : "link";

    private static string E(string s) => WebUtility.HtmlEncode(s);
}
