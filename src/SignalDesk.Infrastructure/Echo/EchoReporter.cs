using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Email;
using SignalDesk.Infrastructure.Metrics;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Echo;

/// <summary>Day 11: sends the daily stand-up (Telegram) and the weekly report and the morning's topics (email), each once per period even across restarts.</summary>
public sealed class EchoReporter(SignalDeskDbContext db, EchoDesk desk, MetricsDesk metrics, TelegramClient telegram, IEmailSender email, IActivityLogger activity,
    IOptions<ContentOptions> content, TimeProvider clock, ILogger<EchoReporter> log)
{
    public const int MaxAttempts = 3;
    public static readonly TimeSpan StandupCatchUp = TimeSpan.FromHours(4);
    public static readonly TimeSpan WeeklyCatchUp = TimeSpan.FromHours(24);
    public static readonly TimeSpan TopicsCatchUp = TimeSpan.FromHours(2);
    public static readonly TimeOnly WeeklyAt = new(9, 0);

    private string Web => content.Value.WebBaseUrl.TrimEnd('/');
    public bool TelegramReady => telegram.IsConfigured;

    /// <summary>Sends whatever is due now, for every real workspace. Called every minute.</summary>
    public async Task<int> RunDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var sent = 0;
        foreach (var w in await db.Workspaces.AsNoTracking().Where(w => w.Kind == WorkspaceKind.Real && w.NewsShift).ToListAsync(ct))
        {
            var s = await desk.SettingsAsync(w.Id, ct);
            var today = desk.Today(w);
            if (s.StandupEnabled && telegram.IsConfigured && LocalTime.TryTime(s.StandupAt, out var at) && Due(LocalTime.ToUtc(today, at, w.Timezone), StandupCatchUp))
                sent += await OnceAsync(w, EchoReportKind.Standup, today, () => SendStandupAsync(w, ct), ct) ? 1 : 0;
            var monday = LocalTime.Monday(today);
            if (s.ReportEnabled && s.ReportEmail.Length > 0 && email.IsReady && Due(LocalTime.ToUtc(monday, WeeklyAt, w.Timezone), WeeklyCatchUp))
                sent += await OnceAsync(w, EchoReportKind.Weekly, monday, () => SendWeeklyAsync(w, monday.AddDays(-7), s.ReportEmail, false, ct), ct) ? 1 : 0;
            // The shift sends the topics itself; this is the second and third try when the email didn't go out.
            if (await db.EchoReports.AnyAsync(r => r.WorkspaceId == w.Id && r.Kind == EchoReportKind.Topics && r.Period == today && r.SentAt == null && r.Attempts < MaxAttempts && r.CreatedAt > now - TopicsCatchUp, ct))
                sent += await EmailTopicsAsync(w, ct) ? 1 : 0;
        }
        return sent;

        bool Due(DateTime at, TimeSpan late) => now >= at && now - at <= late;
    }

    /// <summary>After the morning shift: today's topics to the owner's address, once a day. False when it is off, not set up, already sent or refused.</summary>
    public async Task<bool> EmailTopicsAsync(Workspace w, CancellationToken ct)
    {
        var s = await desk.SettingsAsync(w.Id, ct);
        if (w.Kind != WorkspaceKind.Real || !s.TopicsEmailEnabled || s.ReportEmail.Length == 0 || !email.IsReady) return false;
        return await OnceAsync(w, EchoReportKind.Topics, desk.Today(w), () => SendTopicsAsync(w, s.ReportEmail, ct), ct);
    }

    /// <summary>The cards of today that still wait for a decision; says so when there are none.</summary>
    public async Task<string> SendTopicsAsync(Workspace w, string to, CancellationToken ct)
    {
        var today = desk.Today(w);
        var (from, _) = LocalTime.Range(today, 1, w.Timezone);
        var topics = await db.Topics.AsNoTracking().Where(t => t.WorkspaceId == w.Id && t.BuiltAt >= from && (t.Status == TopicStatus.Card || t.Status == TopicStatus.NeedsLook)).OrderBy(t => t.Rank).ToListAsync(ct);
        var (subject, html) = TopicsEmail.Build(w, topics.Where(t => t.Status == TopicStatus.Card).ToList(), topics.Count(t => t.Status == TopicStatus.NeedsLook), today, Web);
        await email.SendAsync(to, subject, Plain(html), html, ct);
        return subject;
    }

    private async Task<bool> OnceAsync(Workspace w, EchoReportKind kind, DateOnly period, Func<Task<string>> send, CancellationToken ct)
    {
        var row = await db.EchoReports.SingleOrDefaultAsync(r => r.WorkspaceId == w.Id && r.Kind == kind && r.Period == period, ct);
        if (row is { SentAt: not null } or { Attempts: >= MaxAttempts }) return false;
        if (row is null) db.EchoReports.Add(row = new EchoReport { WorkspaceId = w.Id, Kind = kind, Period = period, CreatedAt = clock.GetUtcNow().UtcDateTime });
        row.Attempts++;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return false; }   // another instance has it
        try
        {
            row.Text = await send();
            row.SentAt = clock.GetUtcNow().UtcDateTime;
            row.Error = null;
            await db.SaveChangesAsync(CancellationToken.None);
            await activity.LogAsync(w.Id, "echo", kind switch { EchoReportKind.Standup => ActivityActions.EchoStandupSent, EchoReportKind.Topics => ActivityActions.EchoTopicsEmailed, _ => ActivityActions.EchoReportSent }, new { period }, null, CancellationToken.None);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("{Kind} for {Workspace} not sent (try {Attempt}): {Message}", kind, w.Slug, row.Attempts, ex.Message);
            row.Error = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
            await db.SaveChangesAsync(CancellationToken.None);
            return false;
        }
    }

    // --- Stand-up --------------------------------------------------------------------------------------------------

    public async Task<string> SendStandupAsync(Workspace w, CancellationToken ct)
    {
        var text = StandupMessage(w.Name, await desk.StandupAsync(w, ct), Web);
        await telegram.SendMessageAsync(telegram.OwnerChatId, text, null, ct);
        return text;
    }

    public static string StandupMessage(string workspace, Standup s, string web)
    {
        static string E(string x) => WebUtility.HtmlEncode(x);
        static string Cut(string x) => x.Length > 130 ? x[..129] + "…" : x;
        var sb = new StringBuilder($"🧑‍💻 <b>Echo's stand-up</b> · {E(workspace)} · {s.Day.ToString("ddd d MMM", CultureInfo.InvariantCulture)}\n");
        if (s.Paused is not null) sb.Append($"\n⏸ {E(s.Paused)}\n");
        sb.Append($"\n<b>Yesterday</b>\n{E(s.Yesterday)}\n\n<b>Today</b>\n{E(s.Today)}\n");
        if (s.Next.Count > 0) sb.Append("\n<b>Next</b>\n").Append(string.Join("\n", s.Next.Take(6).Select(n => "• " + E(Cut(n))))).Append('\n');
        sb.Append("\n<b>Waiting on you</b>\n");
        if (s.Waiting.Count == 0) sb.Append("Nothing. All clear ✅");
        else
        {
            sb.Append(string.Join("\n", s.Waiting.Take(8).Select(x => $"• <a href=\"{E(web + x.Link)}\">{E(Cut(x.Text))}</a>")));
            if (s.Waiting.Count > 8) sb.Append($"\n…and {s.Waiting.Count - 8} more");
        }
        return sb.ToString();
    }

    // --- Weekly report ---------------------------------------------------------------------------------------------

    /// <summary>The week from <paramref name="monday"/>. A test covers the running week and says so.</summary>
    public async Task<string> SendWeeklyAsync(Workspace w, DateOnly monday, string to, bool test, CancellationToken ct)
    {
        var (subject, html) = await WeeklyAsync(w, monday, test, ct);
        await email.SendAsync(to, subject, Plain(html), html, ct);
        return subject;
    }

    private sealed record Post(string Title, List<(string Channel, string? Url)> Links);

    public async Task<(string Subject, string Html)> WeeklyAsync(Workspace w, DateOnly monday, bool test, CancellationToken ct)
    {
        var (a, b) = LocalTime.Range(monday, 7, w.Timezone);
        var work = await desk.WorkAsync(w, monday, 7, ct);
        var sheet = await desk.TimesheetAsync(w, monday, ct);
        var rows = await (from p in desk.Live(w.Id, a, b)
                          join k in db.ContentPacks.AsNoTracking() on p.PackId equals k.Id
                          join t in db.Topics.AsNoTracking() on k.TopicId equals t.Id
                          orderby p.PublicAt ?? p.CreatedAt
                          select new { p.PackId, p.Channel, p.Url, t.Title }).ToListAsync(ct);
        var posts = rows.GroupBy(r => r.PackId).Select(g => new Post(g.First().Title, g.DistinctBy(x => x.Channel).Select(x => (EchoDesk.Channel(x.Channel), (string?)x.Url)).ToList())).ToList();
        // Well-backed stories nobody picked: the best start for next week's ideas.
        var min = await db.TopicSettings.Where(s => s.WorkspaceId == w.Id).Select(s => (int?)s.MinTrust).SingleOrDefaultAsync(ct) ?? 80;
        var ideas = (await db.Topics.AsNoTracking().Where(t => t.WorkspaceId == w.Id && t.BuiltAt >= a && t.BuiltAt < b && t.Status == TopicStatus.Card && t.Trust >= min)
            .OrderByDescending(t => t.Score).Select(t => new { t.Title, t.Links, t.Trust }).Take(30).ToListAsync(ct)).DistinctBy(t => t.Title).Take(3).ToList();

        static string E(string x) => WebUtility.HtmlEncode(x);
        static string Safe(string? u) => u is not null && (u.StartsWith("https://", StringComparison.Ordinal) || u.StartsWith("http://", StringComparison.Ordinal)) ? E(u) : "";
        var inv = CultureInfo.InvariantCulture;
        var range = $"{monday.ToString("d MMM", inv)} – {monday.AddDays(6).ToString("d MMM yyyy", inv)}";
        var subject = $"{(test ? "[Test] " : "")}Echo's week, {range}: {posts.Count} {(posts.Count == 1 ? "story" : "stories")} published";
        string H(string t) => $"<h2 style=\"font-size:16px;margin:24px 0 8px;color:#0f766e\">{E(t)}</h2>";
        string Box(string label, string value) => $"<td style=\"padding:10px 12px;background:#f1f0ea;border-radius:8px;width:33%\"><div style=\"font-size:12px;color:#5b6560\">{E(label)}</div><div style=\"font-size:18px;font-weight:600\">{E(value)}</div></td>";
        var s = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"></head>"
            + "<body style=\"margin:0;background:#f7f6f2;font-family:Segoe UI,Arial,sans-serif;color:#17211d;font-size:15px;line-height:1.5\"><div style=\"max-width:560px;margin:0 auto;padding:20px 16px\">");
        s.Append($"<p style=\"margin:0;color:#5b6560;font-size:13px\">SignalDesk · {E(w.Name)}</p><h1 style=\"font-size:22px;margin:4px 0 4px\">Echo's weekly report</h1><p style=\"margin:0 0 16px;color:#5b6560\">{E(range)}</p>");
        if (test) s.Append("<p style=\"background:#fdf0d5;padding:8px 12px;border-radius:8px\">This is a test with the numbers of the running week. The real report comes on Monday at 09:00.</p>");
        s.Append("<table role=\"presentation\" style=\"width:100%;border-spacing:6px 0;margin:0 -6px\"><tr>").Append(Box("Stories published", posts.Count.ToString(inv)))
            .Append(Box("AI cost", "$" + sheet.Usd.ToString("0.00", inv))).Append(Box("Cost per story", sheet.UsdPerStory is { } c ? "$" + c.ToString("0.00", inv) : "–")).Append("</tr></table>");
        s.Append(H("What Echo did")).Append($"<p style=\"margin:0\">{E(StandupRules.Line(work))} It worked {E(Hours(sheet.Minutes))}.</p>");
        s.Append(H("Published"));
        if (posts.Count == 0) s.Append("<p style=\"margin:0\">Nothing went out this week.</p>");
        foreach (var p in posts)
            s.Append($"<p style=\"margin:0 0 10px\"><strong>{E(p.Title)}</strong><br>").Append(string.Join(" · ", p.Links.Select(l => Safe(l.Url) is { Length: > 0 } u ? $"<a style=\"color:#0f766e\" href=\"{u}\">{E(l.Channel)}</a>" : E(l.Channel)))).Append("</p>");
        // Day 12: how the week's posts are doing, and what Echo changed because of it.
        var numbers = await metrics.PostsAsync(w, a, b, ct);
        // YouTube's views stand on their own lines: they may not be added to other channels' numbers.
        var own = numbers.Where(n => MetricsDesk.MayCalculate(n.Channel)).ToList();
        var measured = own.Where(n => n.Views is not null).OrderByDescending(n => n.Views).ToList();
        var tube = numbers.Where(n => !MetricsDesk.MayCalculate(n.Channel) && n.Views is not null).ToList();
        if (measured.Count + tube.Count > 0) s.Append(H("How it did"));
        if (measured.Count > 0)
        {
            var top = measured[0];
            s.Append($"<p style=\"margin:0 0 8px\">LinkedIn and Instagram: {Count(measured.Sum(n => n.Views!.Value))} views so far on {measured.Count} of {own.Count} post{(own.Count == 1 ? "" : "s")}")
                .Append(measured.Count > 1 ? $". Most seen: <strong>{E(top.Title)}</strong> on {E(top.Channel)}, {Count(top.Views!.Value)} views.</p>" : ".</p>");
        }
        foreach (var n in tube)
            s.Append($"<p style=\"margin:0 0 8px\">YouTube: {E(n.Title)}, {Count(n.Views!.Value)} view{(n.Views == 1 ? "" : "s")}.</p>");
        if (numbers.Any(n => n.Channel == "LinkedIn" && n.Views is null))
            s.Append($"<p style=\"margin:0 0 8px;color:#5b6560\">LinkedIn's numbers aren't in yet: <a style=\"color:#0f766e\" href=\"{E(Web)}/metrics\">add them on the Metrics page</a>.</p>");
        var review = await db.WeightReviews.AsNoTracking().Where(r => r.WorkspaceId == w.Id && r.At >= b).OrderBy(r => r.At).FirstOrDefaultAsync(ct);
        if (review is not null && !review.Before.SequenceEqual(review.After)) s.Append($"<p style=\"margin:0 0 8px\">Topic scoring adjusted: {E(review.Reason)}</p>");
        if (sheet.Totals.Count > 0)
        {
            s.Append(H("Where the time and money went")).Append("<table style=\"width:100%;border-collapse:collapse;font-size:14px\">");
            foreach (var t in sheet.Totals)
                s.Append($"<tr><td style=\"padding:6px 0;border-top:1px solid #e3e1d8\">{E(t.Task)} ×{t.Count}</td><td style=\"padding:6px 0;border-top:1px solid #e3e1d8;text-align:right;white-space:nowrap\">{E(Hours(t.Minutes))}</td><td style=\"padding:6px 0;border-top:1px solid #e3e1d8;text-align:right;white-space:nowrap;padding-left:12px\">{(t.Usd is > 0 and < 0.01m ? "&lt; $0.01" : "$" + t.Usd.ToString("0.00", inv))}</td></tr>");
            s.Append("</table>");
        }
        if (ideas.Count > 0)
        {
            s.Append(H("Good stories you didn't pick"));
            foreach (var i in ideas)
                s.Append($"<p style=\"margin:0 0 8px\">{(i.Links.Count > 0 && Safe(i.Links[0]) is { Length: > 0 } u ? $"<a style=\"color:#0f766e\" href=\"{u}\">{E(i.Title)}</a>" : E(i.Title))} <span style=\"color:#5b6560\">(trust {i.Trust})</span></p>");
        }
        s.Append($"<p style=\"margin:28px 0 0\"><a style=\"background:#0f766e;color:#fff;padding:10px 16px;border-radius:8px;text-decoration:none\" href=\"{E(Web)}/echo\">Open Echo's page</a></p>");
        s.Append("<p style=\"margin:20px 0 0;color:#5b6560;font-size:12px\">Costs are estimates from the providers' list prices. Turn the report off on Echo's page.</p></div></body></html>");
        return (subject, s.ToString());
    }

    private static string Count(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    public static string Hours(double minutes) => minutes < 1 ? "less than 1 min" : minutes < 90 ? $"{Math.Round(minutes)} min" : $"{(minutes / 60).ToString("0.#", CultureInfo.InvariantCulture)} h";

    private static string Plain(string html)
    {
        var body = html[(html.IndexOf("<body", StringComparison.Ordinal))..];
        body = System.Text.RegularExpressions.Regex.Replace(body, "</(p|h1|h2|tr|div)>|<br>", "\n");
        body = System.Text.RegularExpressions.Regex.Replace(body, "<[^>]+>", " ");
        return string.Join("\n", WebUtility.HtmlDecode(body).Split('\n').Select(l => System.Text.RegularExpressions.Regex.Replace(l, " +", " ").Trim()).Where(l => l.Length > 0));
    }

    public static bool ValidEmail(string? address) => address is { Length: > 3 and <= 200 } && MailAddress.TryCreate(address, out var m) && m.Address == address && m.Host.Contains('.');
}
