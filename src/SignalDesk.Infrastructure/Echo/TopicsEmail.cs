using System.Globalization;
using System.Net;
using System.Text;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Echo;

/// <summary>
/// The morning's topic cards as an email, the same content as on Telegram. It has links, not a pick button: mail programs open links by
/// themselves to check them, and that must never pick a topic.
/// </summary>
public static class TopicsEmail
{
    public static (string Subject, string Html) Build(Workspace w, IReadOnlyList<Topic> cards, int needsLook, DateOnly day, string web)
    {
        static string E(string x) => WebUtility.HtmlEncode(x);
        var inv = CultureInfo.InvariantCulture;
        var page = $"{web}/topics?ws={Uri.EscapeDataString(w.Slug)}";
        var date = day.ToString("ddd d MMM", inv);
        var subject = cards.Count switch
        {
            0 => $"{date}: no topic passed today",
            1 => $"{date}: {cards[0].Title}",
            _ => $"{date}: {cards.Count} topics, first \"{cards[0].Title}\"",
        };
        string Button(string text) => $"<p style=\"margin:20px 0\"><a style=\"background:#0f766e;color:#fff;padding:10px 16px;border-radius:8px;text-decoration:none\" href=\"{E(page)}\">{E(text)}</a></p>";
        var s = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"></head>"
            + "<body style=\"margin:0;background:#f7f6f2;font-family:Segoe UI,Arial,sans-serif;color:#17211d;font-size:15px;line-height:1.5\"><div style=\"max-width:560px;margin:0 auto;padding:20px 16px\">");
        s.Append($"<p style=\"margin:0;color:#5b6560;font-size:13px\">SignalDesk · {E(w.Name)}</p><h1 style=\"font-size:22px;margin:4px 0 16px\">{(cards.Count == 0 ? "No topic passed today" : cards.Count == 1 ? "Today's topic" : "Today's topics")}</h1>");
        if (cards.Count == 0)
            s.Append("<p style=\"margin:0\">Echo read the news, and no story was backed up well enough. Nothing to do.").Append(needsLook > 0 ? $" {needsLook} came close: see <strong>Needs a look</strong> on the Topics page." : "").Append("</p>");
        foreach (var t in cards)
        {
            s.Append("<div style=\"background:#fff;border:1px solid #e3e1d8;border-radius:10px;padding:14px 16px;margin:0 0 12px\">");
            s.Append($"<div style=\"font-size:12px;color:#5b6560\">Interest {t.Score}{(t.Trust is { } trust ? $" · Trust {trust}" : "")}</div><h2 style=\"font-size:17px;margin:2px 0 8px\">{E(t.Title)}</h2>");
            if (t.WhatHappened.Length > 0) s.Append($"<p style=\"margin:0 0 8px\">{E(t.WhatHappened)}</p>");
            if (t.WhyItMatters.Length > 0) s.Append($"<p style=\"margin:0 0 8px\"><strong>Why it matters:</strong> {E(t.WhyItMatters)}</p>");
            if (t.Angle.Length > 0) s.Append($"<p style=\"margin:0 0 8px\"><strong>Angle:</strong> {E(t.Angle)}</p>");
            var links = t.Links.Where(l => Uri.TryCreate(l, UriKind.Absolute, out var u) && u.Scheme is "http" or "https").Select(l => $"<a style=\"color:#0f766e\" href=\"{E(l)}\">{E(TopicCards.Site(l))}</a>").ToList();
            if (links.Count > 0) s.Append($"<p style=\"margin:0;font-size:13px\">Sources: {string.Join(" · ", links)}</p>");
            s.Append("</div>");
        }
        s.Append(Button(cards.Count == 0 ? "Open the Topics page" : "Pick in SignalDesk"));
        if (cards.Count > 0) s.Append("<p style=\"margin:0;color:#5b6560\">Or tap Pick on Telegram. Nothing is written or posted until you pick a topic.</p>");
        s.Append("<p style=\"margin:20px 0 0;color:#5b6560;font-size:12px\">Turn this email off on Echo's page.</p></div></body></html>");
        return (subject, s.ToString());
    }
}
