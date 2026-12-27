using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Radar;
using SignalDesk.Infrastructure.Topics;

namespace SignalDesk.Api.Content;

/// <summary>
/// Day 10: the backup start of the morning shift on the deployed API (cloud n8n starts it first). Every minute it checks
/// whether today's DailyAt (in TimeZone) has passed and no scheduled shift has run today; then it runs every workspace and
/// sends the topic cards, as n8n does.
/// A server that was asleep at 06:30 catches up when it wakes, up to three hours late.
/// </summary>
public sealed class ShiftTimer(IServiceScopeFactory scopes, IOptions<RadarOptions> options, TimeProvider clock, ILogger<ShiftTimer> log) : BackgroundService
{
    public static readonly TimeSpan CatchUp = TimeSpan.FromHours(3);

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

    private async Task TickAsync(CancellationToken ct)
    {
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var due = DueUtc(now, o.DailyAt, o.TimeZone);
        if (now < due || now - due > CatchUp) return;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        // Any scheduled shift today counts, so a cloud n8n run at 06:30 stops this 06:45 backup.
        var dayStart = DueUtc(now, "00:00", o.TimeZone);
        if (await db.Shifts.AnyAsync(s => s.Trigger == ShiftTrigger.Schedule && s.StartedAt >= dayStart, ct)) return;

        var runner = scope.ServiceProvider.GetRequiredService<ShiftRunner>();
        var pipeline = scope.ServiceProvider.GetRequiredService<MorningPipeline>();
        var activity = scope.ServiceProvider.GetRequiredService<IActivityLogger>();
        var cache = runner.NewCache();
        foreach (var w in await db.Workspaces.AsNoTracking().Where(w => w.PausedAt == null && w.NewsShift).OrderBy(w => w.Name).ToListAsync(ct))
        {
            try
            {
                var shift = await runner.RunAsync(w, ShiftTrigger.Schedule, "timer", cache, ct);
                await activity.LogAsync(w.Id, "echo", ActivityActions.ShiftRun,
                    new { shift.Id, status = shift.Status.ToString(), shift.ItemsNew, shift.SourcesFailed, trigger = "timer" }, null, ct);
                await pipeline.AfterShiftAsync(w, shift, sendToTelegram: true, null, ct);
                log.LogInformation("Morning shift for {Workspace}: {Status}, {New} new", w.Slug, shift.Status, shift.ItemsNew);
            }
            catch (ShiftAlreadyRunningException ex) { log.LogWarning("{Message}", ex.Message); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Morning shift failed for {Workspace}", w.Slug); }
        }
        await scope.ServiceProvider.GetRequiredService<SignalDesk.Infrastructure.Channels.ChannelHealth>().RunSafelyAsync(ct);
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
