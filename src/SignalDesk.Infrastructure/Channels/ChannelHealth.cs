using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Channels;

/// <summary>
/// Once a day, after the morning shift: can Echo still publish? Instagram is asked (a read only, nothing is posted), and the
/// LinkedIn and YouTube sign-ins are checked for their end date. The owner hears about a problem in the morning, not when a post fails.
/// </summary>
public sealed class ChannelHealth(SignalDeskDbContext db, InstagramConnector instagram, TelegramClient telegram, TimeProvider clock,
    ILogger<ChannelHealth> log)
{
    public static readonly TimeSpan YouTubeWarning = TimeSpan.FromDays(2);
    public static readonly TimeSpan LinkedInWarning = TimeSpan.FromDays(7);

    /// <summary>Returns the problems found, after telling the owner about them.</summary>
    public async Task<IReadOnlyList<string>> CheckAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await (from c in db.ChannelConnections.AsNoTracking()
                          join w in db.Workspaces.AsNoTracking() on c.WorkspaceId equals w.Id
                          where w.Kind != WorkspaceKind.Fictional
                          select new { Connection = c, Workspace = w }).ToListAsync(ct);
        var problems = new List<string>();
        foreach (var r in rows)
        {
            var c = r.Connection;
            var where = $"{r.Workspace.Name}, {c.AccountName}";
            if (c.Channel == InstagramConnector.Channel)
            {
                try { await instagram.LimitAsync(r.Workspace.Id, ct); }
                catch (InstagramAuthException ex) { problems.Add($"Instagram ({where}): {ex.Message}"); }
                catch (HttpRequestException ex) when (ex.StatusCode is { } code && (int)code is >= 400 and < 500 and not 429)
                {
                    problems.Add($"Instagram ({where}) can't be reached with SignalDesk's access, so Reels won't publish. Open Instagram and check for a "
                        + $"notice on the account, then reconnect it in Settings. Meta's answer: {ex.Message}");
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    log.LogInformation("Instagram check skipped today: {Message}", ex.Message);   // Meta is down or slow: not a problem with the account
                }
                continue;
            }
            var (name, warn) = c.Channel == LinkedInConnector.Channel ? ("LinkedIn", LinkedInWarning) : c.Channel == YouTubeConnector.Channel ? ("YouTube", YouTubeWarning) : ("", TimeSpan.Zero);
            if (name.Length == 0 || c.ExpiresAt - now > warn) continue;
            problems.Add(c.ExpiresAt <= now
                ? $"{name} ({where}): the sign-in has ended. Reconnect it in Settings."
                : $"{name} ({where}): the sign-in ends {TopicCards.WhenText(c.ExpiresAt, r.Workspace.Timezone)}. Reconnect it in Settings before then.");
        }
        foreach (var p in problems) log.LogWarning("Channel check: {Problem}", p);
        if (problems.Count > 0 && telegram.IsConfigured)
        {
            var text = "🔌 <b>A channel needs you</b>\n" + string.Join("\n", problems.Select(p => "• " + WebUtility.HtmlEncode(p)));
            try { await telegram.SendMessageAsync(telegram.OwnerChatId, text, null, ct); }
            catch (HttpRequestException ex) { log.LogWarning("Channel note not sent: {Message}", ex.Message); }
        }
        return problems;
    }

    /// <summary>The check for the morning run: a fault in it never spoils the shift.</summary>
    public async Task RunSafelyAsync(CancellationToken ct)
    {
        try { await CheckAsync(ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogError(ex, "Channel check failed"); }
    }
}
