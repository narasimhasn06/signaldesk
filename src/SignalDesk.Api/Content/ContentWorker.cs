using Microsoft.EntityFrameworkCore;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Topics;

namespace SignalDesk.Api.Content;

/// <summary>
/// Runs the writer off the request path: a Pick (web or Telegram) queues "build", Telegram's Regenerate queues
/// "regenerate". One job at a time keeps Gemini calls and Telegram messages in order.
/// When the workspace sends cards to Telegram, the finished LinkedIn draft goes there for Approve.
/// </summary>
public sealed class ContentWorker(ContentQueue queue, IServiceScopeFactory scopes, TimeProvider clock, ILogger<ContentWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await foreach (var job in queue.Reader.ReadAllAsync(stop))
        {
            using var scope = scopes.CreateScope();
            var packs = scope.ServiceProvider.GetRequiredService<ContentPackService>();
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            try
            {
                if (job.Kind == "build")
                {
                    var topic = await db.Topics.SingleOrDefaultAsync(t => t.Id == job.Id, stop);
                    if (topic is null) continue;
                    var result = await packs.BuildAsync(topic, job.Actor, null, stop);
                    log.LogInformation("Content pack for {Topic}: {Message}", topic.Title, result.Message);
                    if (result.Pack is { SentAt: null } pack)
                    {
                        var settings = await TopicBuilder.SettingsFor(db, pack.WorkspaceId, clock.GetUtcNow().UtcDateTime, stop);
                        if (settings.SendToTelegram) await packs.SendToTelegramAsync(pack, null, stop);
                        // Day 11: permission L3 may schedule a low-risk LinkedIn post by itself; anything else waits for approval.
                        await scope.ServiceProvider.GetRequiredService<SignalDesk.Infrastructure.Echo.AutoPoster>().TryAsync(pack, stop);
                    }
                }
                else if (job.Kind == "rewrite")
                {
                    var pack = await packs.FindAsync(job.Id, stop);
                    if (pack is not null) log.LogInformation("Rewrite {PackId}: {Message}", pack.Id,
                        (await packs.RewriteDraftAsync(pack, ContentChannel.LinkedIn, job.Instruction ?? "", job.Actor, null, stop)).Message);
                }
                else if (job.Kind == "regenerate")
                {
                    var pack = await packs.FindAsync(job.Id, stop);
                    if (pack is not null) log.LogInformation("Regenerate {PackId}: {Message}", pack.Id, (await packs.RegenerateAsync(pack, job.Actor, null, stop)).Message);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Content job {Kind} {Id} failed", job.Kind, job.Id);
            }
        }
    }
}
