using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Echo;
using SignalDesk.Infrastructure.Metrics;
using SignalDesk.Infrastructure.Radar;

namespace SignalDesk.Api.Content;

/// <summary>
/// Day 11: every minute, sends the stand-up or weekly report that is due. On only where the morning shift's timer is on (the deployed
/// server), so a laptop running the same bot never sends a second one.
/// </summary>
public sealed class EchoTimer(IServiceScopeFactory scopes, IOptions<RadarOptions> options, ILogger<EchoTimer> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!options.Value.TimerEnabled) return;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                // Day 12: the numbers first, so the reports carry today's.
                await scope.ServiceProvider.GetRequiredService<MetricsReader>().RunDueAsync(stop);
                await scope.ServiceProvider.GetRequiredService<WeightCoach>().RunDueAsync(stop);
                var sent = await scope.ServiceProvider.GetRequiredService<EchoReporter>().RunDueAsync(stop);
                if (sent > 0) log.LogInformation("Echo sent {Count} report(s)", sent);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Echo timer error"); }
            try { await Task.Delay(TimeSpan.FromMinutes(1), stop); } catch (OperationCanceledException) { break; }
        }
    }
}
