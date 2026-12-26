using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Metrics;
using SignalDesk.Infrastructure.Providers;
using SignalDesk.Infrastructure.Radar;

namespace SignalDesk.Api.Content;

/// <summary>Day 12: every 20 seconds stores the calls to outside services; on the deployed server it also sends the alerts and LinkedIn reminders.</summary>
public sealed class ProviderWorker(IServiceScopeFactory scopes, IOptions<ProviderOptions> options, IOptions<RadarOptions> radar, ILogger<ProviderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!options.Value.WatchEnabled) return;
        for (var round = 0; !stop.IsCancellationRequested; round++)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(20), stop); } catch (OperationCanceledException) { break; }
            try
            {
                using var scope = scopes.CreateScope();
                var watch = scope.ServiceProvider.GetRequiredService<ProviderWatch>();
                // The alerts first: they must go out even when the database is the thing that is down.
                if (radar.Value.TimerEnabled) await watch.AlertAsync(stop);
                await watch.StoreAsync(stop);
                if (round % 180 == 0) await watch.CleanAsync(stop);
                if (radar.Value.TimerEnabled && round % 15 == 0) await scope.ServiceProvider.GetRequiredService<LinkedInReminder>().RunDueAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Service watch error"); }
        }
    }
}
