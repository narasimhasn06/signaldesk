namespace SignalDesk.Worker;

/// <summary>Writes one log line a minute so you can see the worker is alive.</summary>
public sealed class HeartbeatService(ILogger<HeartbeatService> log, TimeProvider clock) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        log.LogInformation("Echo worker started");
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            log.LogInformation("Echo worker heartbeat at {Time:HH:mm} UTC", clock.GetUtcNow());
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
