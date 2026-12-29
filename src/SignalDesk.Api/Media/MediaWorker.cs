using Microsoft.Extensions.Options;
using SignalDesk.Infrastructure.Media;

namespace SignalDesk.Api.Media;

/// <summary>
/// Renders queued avatar renders, then composes queued Shorts, one at a time (ElevenLabs lip sync runs two jobs at most per workspace, and one at a
/// time keeps the measured credit use per render accurate). Renders cut off by a restart start again; Shorts are marked failed.
/// </summary>
public sealed class MediaWorker(IServiceScopeFactory scopes, IOptions<MediaOptions> options, ILogger<MediaWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!options.Value.WorkerEnabled)
        {
            log.LogInformation("Media worker is off (Media:WorkerEnabled=false)");
            return;
        }
        await Task.Yield();
        try
        {
            using var scope = scopes.CreateScope();
            var requeued = await scope.ServiceProvider.GetRequiredService<RenderService>().RequeueInterruptedAsync(stop);
            if (requeued > 0) log.LogInformation("Requeued {Count} render(s) cut off by a restart", requeued);
            var failed = await scope.ServiceProvider.GetRequiredService<ComposeService>().FailInterruptedAsync(stop);
            if (failed > 0) log.LogWarning("{Count} Short(s) cut off by a restart marked failed: compose them again", failed);
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            log.LogWarning(ex, "Could not requeue interrupted renders");
        }

        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var done = await scope.ServiceProvider.GetRequiredService<RenderService>().ProcessNextAsync(stop);
                if (done is not null)
                {
                    log.LogInformation("Render {RenderId}: {Status} {Error}", done.Id, done.Status, done.Error);
                    continue;
                }
                // Day 7: when no render is waiting, put together the next Short.
                var composed = await scope.ServiceProvider.GetRequiredService<ComposeService>().ProcessNextAsync(stop);
                if (composed is not null)
                {
                    log.LogInformation("Short {CompositionId}: {Status} {Error}", composed.Id, composed.Status, composed.Error);
                    if (composed.Status == SignalDesk.Core.Domain.RenderStatus.Ready)
                        await scope.ServiceProvider.GetRequiredService<SignalDesk.Infrastructure.Content.PhoneApproval>().SendVideoAsync(composed.Id, stop);
                    continue;
                }
                await Task.Delay(TimeSpan.FromSeconds(5), stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Media worker error; retrying in 15 s");
                try { await Task.Delay(TimeSpan.FromSeconds(15), stop); } catch (OperationCanceledException) { break; }
            }
        }
    }
}
