using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Metrics;

/// <summary>Day 12: asks once, two days after a LinkedIn post, for its numbers; only between 09:00 and 20:00, and not when they are already in.</summary>
public sealed class LinkedInReminder(SignalDeskDbContext db, TelegramClient telegram, IOptions<ContentOptions> content, TimeProvider clock, ILogger<LinkedInReminder> log)
{
    public static readonly TimeSpan After = TimeSpan.FromHours(48);
    public static readonly TimeSpan Until = TimeSpan.FromDays(10);

    public async Task<int> RunDueAsync(CancellationToken ct)
    {
        if (!telegram.IsConfigured) return 0;
        var now = clock.GetUtcNow().UtcDateTime;
        var asked = 0;
        foreach (var w in await db.Workspaces.AsNoTracking().Where(w => w.Kind == WorkspaceKind.Real).ToListAsync(ct))
        {
            if (LocalTime.ToLocal(now, w.Timezone).Hour is < 9 or >= 20) continue;
            var (newest, oldest) = (now - After, now - Until);
            var due = await db.Publications.Where(p => p.WorkspaceId == w.Id && p.Channel == ContentChannel.LinkedIn && p.Succeeded && p.NumbersAskedAt == null
                && p.CreatedAt <= newest && p.CreatedAt >= oldest).OrderBy(p => p.CreatedAt).ToListAsync(ct);
            foreach (var p in due)
            {
                var settled = p.CreatedAt + WeightCoach.Settled;
                if (await db.MetricReadings.AnyAsync(m => m.PublicationId == p.Id && m.ReadAt >= settled && m.Views != null, ct)) continue;
                var title = await (from k in db.ContentPacks join t in db.Topics on k.TopicId equals t.Id where k.Id == p.PackId select t.Title).FirstOrDefaultAsync(ct) ?? "your post";
                // Marked first: a message that fails is better than one every five minutes.
                p.NumbersAskedAt = now;
                await db.SaveChangesAsync(ct);
                try { await telegram.SendMessageAsync(telegram.OwnerChatId, Text(title, p.Url, $"{content.Value.WebBaseUrl.TrimEnd('/')}/metrics?post={p.Id}"), null, ct); asked++; }
                catch (HttpRequestException ex) { log.LogWarning("LinkedIn reminder not sent: {Message}", ex.Message); }
            }
        }
        return asked;
    }

    public static string Text(string title, string? post, string metrics)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder($"📊 <b>LinkedIn numbers, please</b>\n<i>{E(title)}</i> has been up for two days.\n\n");
        sb.Append(post is null ? "1. Open the post on LinkedIn" : $"1. <a href=\"{E(post)}\">Open the post</a>").Append(" and click <b>View analytics</b>.\n2. Press Ctrl+A, then Ctrl+C.\n");
        return sb.Append($"3. <a href=\"{E(metrics)}\">Open Metrics</a> and paste.").ToString();
    }
}
