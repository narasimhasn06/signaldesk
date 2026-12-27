using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;

namespace SignalDesk.Api.Content;

public sealed class SchedulerOptions
{
    public const string Section = "Scheduler";
    /// <summary>Off in tests (they run ScheduleService.RunDueAsync themselves).</summary>
    public bool Enabled { get; set; } = true;
    public int IntervalSeconds { get; set; } = 30;
}

/// <summary>
/// Day 10: every 30 seconds (or at once when Publish now kicks it) publishes the posts whose time has come. Posts left
/// Publishing by a restart are marked failed first, never sent twice.
/// </summary>
public sealed class SchedulerWorker(IServiceScopeFactory scopes, SchedulerSignal signal, IOptions<SchedulerOptions> options, ILogger<SchedulerWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!options.Value.Enabled)
        {
            log.LogInformation("Scheduler is off (Scheduler:Enabled=false)");
            return;
        }
        await Task.Yield();
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.Value.IntervalSeconds, 5, 300));
        var recovered = false;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var schedules = scope.ServiceProvider.GetRequiredService<ScheduleService>();
                if (!recovered)
                {
                    var stuck = await schedules.RecoverAsync(stop);
                    if (stuck > 0) log.LogWarning("{Count} scheduled post(s) were cut off by a restart and marked failed", stuck);
                    recovered = true;
                }
                var ran = await schedules.RunDueAsync(stop);
                if (ran > 0) log.LogInformation("Scheduler ran {Count} post(s)", ran);
                await scope.ServiceProvider.GetRequiredService<ThumbnailFollowUp>().RunAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Scheduler error; trying again at the next tick");
            }
            await signal.WaitAsync(interval, stop);
        }
    }
}
