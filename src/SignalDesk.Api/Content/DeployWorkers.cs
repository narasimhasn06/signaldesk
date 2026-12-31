using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Radar;

namespace SignalDesk.Api.Content;

/// <summary>
/// Day 10: the backup start of the morning shift on the deployed API (cloud n8n starts it first). Every minute it checks
/// whether today's DailyAt (in TimeZone) has passed and which workspaces had no scheduled shift today; it runs those and
/// sends the topic cards, as n8n does.
/// A server that was asleep at 06:30 catches up when it wakes, up to three hours late.
/// </summary>
public sealed class ShiftTimer(IServiceScopeFactory scopes, IOptions<RadarOptions> options, TimeProvider clock, MorningRun morning, ILogger<ShiftTimer> log) : BackgroundService
{
    public static readonly TimeSpan CatchUp = TimeSpan.FromHours(3);

    public const int RetryMinutes = 10;
    public const int MaxTries = 6;

    /// <summary>Today's start time in UTC, for the given zone and "HH:mm".</summary>
    public static DateTime DueUtc(DateTime nowUtc, string dailyAt, string timeZone)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
        var at = TimeSpan.TryParse(dailyAt, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : new TimeSpan(6, 30, 0);
        var due = DateTime.SpecifyKind(local.Date + at, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(due, tz);
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var o = options.Value;
        if (!o.TimerEnabled) return;
        log.LogInformation("Shift timer on: every day at {At} ({Zone})", o.DailyAt, o.TimeZone);
        while (!stop.IsCancellationRequested)
        {
            try { await TickAsync(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Shift timer error"); }
            try { await Task.Delay(TimeSpan.FromMinutes(1), stop); } catch (OperationCanceledException) { break; }
        }
    }

    public async Task TickAsync(CancellationToken ct)
    {
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var due = DueUtc(now, o.DailyAt, o.TimeZone);
        if (now < due || now - due > CatchUp) return;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        if (morning.IsRunning) return;
        // Per workspace: one that the 06:30 run did not reach, did not finish, or that failed, gets its shift here. A failed one waits ten minutes
        // and is left alone after six tries in a day.
        var justNow = now.AddMinutes(-RetryMinutes);
        var stale = now.AddMinutes(-o.StaleShiftMinutes);
        var dayStart = DueUtc(now, "00:00", o.TimeZone);
        var missing = await db.Workspaces.AsNoTracking()
            .Where(w => w.PausedAt == null && w.NewsShift && !db.Shifts.Any(s => s.WorkspaceId == w.Id && s.Trigger == ShiftTrigger.Schedule && s.StartedAt >= dayStart
                && (s.Status == ShiftStatus.Running ? s.StartedAt > stale : s.Status != ShiftStatus.Failed || s.StartedAt > justNow))
                && db.Shifts.Count(s => s.WorkspaceId == w.Id && s.Trigger == ShiftTrigger.Schedule && s.StartedAt >= dayStart) < MaxTries)
            .Select(w => w.Id).ToListAsync(ct);
        if (missing.Count > 0) await morning.Start(missing, "timer");
    }
}

/// <summary>Day 10: on the deployed server, fetches the base clips and music from R2 once at start (they don't survive a restart).</summary>
public sealed class MediaAssetsPuller(IServiceScopeFactory scopes, ILogger<MediaAssetsPuller> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        for (var attempt = 1; attempt <= 5 && !stop.IsCancellationRequested; attempt++)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var assets = scope.ServiceProvider.GetRequiredService<MediaAssets>();
                if (!assets.IsConfigured) return;
                var n = await assets.PullAsync(stop);
                log.LogInformation("Media assets ready ({Count} fetched from R2)", n);
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !stop.IsCancellationRequested)
            {
                log.LogWarning("Media assets fetch failed (try {Attempt} of 5): {Message}", attempt, ex.Message);
                try { await Task.Delay(TimeSpan.FromSeconds(30 * attempt), stop); } catch (OperationCanceledException) { return; }
            }
        }
    }
}
