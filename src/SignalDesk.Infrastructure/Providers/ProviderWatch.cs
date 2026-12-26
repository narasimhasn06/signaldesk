using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Infrastructure.Providers;

/// <summary>Stores the noted calls, tells the owner about services that are down or back, and forgets calls after a month.</summary>
public sealed class ProviderWatch(SignalDeskDbContext db, ProviderMonitor monitor, TelegramClient telegram, IOptions<ProviderOptions> options, TimeProvider clock, ILogger<ProviderWatch> log)
{
    public async Task<int> StoreAsync(CancellationToken ct)
    {
        var calls = monitor.TakeCalls();
        if (calls.Count == 0) return 0;
        db.ProviderCalls.AddRange(calls);
        await db.SaveChangesAsync(ct);
        return calls.Count;
    }

    public Task<int> CleanAsync(CancellationToken ct)
    {
        var before = clock.GetUtcNow().UtcDateTime.AddDays(-options.Value.KeepDays);
        return db.ProviderCalls.Where(c => c.At < before).ExecuteDeleteAsync(ct);
    }

    public async Task<int> AlertAsync(CancellationToken ct)
    {
        var alerts = monitor.TakeAlerts();
        foreach (var a in alerts)
        {
            log.LogWarning("{Provider}: {Kind} ({Detail})", a.Provider, a.Kind, a.Detail);
            if (!telegram.IsConfigured) continue;
            try { await telegram.SendMessageAsync(telegram.OwnerChatId, Text(a, clock.GetUtcNow().UtcDateTime), null, ct); }
            catch (HttpRequestException ex) { log.LogWarning("Service alert not sent: {Message}", ex.Message); }
        }
        return alerts.Count;
    }

    public static string Text(ProviderAlert a, DateTime now)
    {
        var minutes = Math.Max(1, (int)Math.Round((now - a.At).TotalMinutes));
        return a.Kind switch
        {
            AlertKind.Down => $"⚠️ <b>{a.Provider} is not answering</b>\n{Providers.Effect(a.Provider)} SignalDesk keeps checking and tells you when it is back.\n<i>{WebUtility.HtmlEncode(a.Detail)}</i>",
            AlertKind.Back => $"✅ <b>{a.Provider} is back</b> after about {minutes} minute{(minutes == 1 ? "" : "s")}.",
            _ => $"🔑 <b>{a.Provider} refused SignalDesk</b>\nThe key, the credit or the plan needs a look in your {a.Provider} account.\n<i>{WebUtility.HtmlEncode(a.Detail)}</i>",
        };
    }
}
