using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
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
                    else if (result.Pack is { } sent) await packs.RefreshTelegramAsync(sent, stop);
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

/// <summary>
/// A restart (every deploy is one) can hit Echo in the middle of writing. A pack that has been "writing" for 20 minutes is written again,
/// instead of staying that way for ever. A picked topic whose writing never began gets its pack too.
/// </summary>
public sealed class StuckPacks(ContentQueue queue, IServiceScopeFactory scopes, IOptions<ContentOptions> options, TimeProvider clock, ILogger<StuckPacks> log) : BackgroundService
{
    public static readonly TimeSpan After = TimeSpan.FromMinutes(20);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), clock);
        do
        {
            try { await ReviveAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Looking for unfinished packs failed"); }
        }
        while (await timer.WaitForNextTickAsync(stop));
    }

    public async Task<int> ReviveAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        var before = clock.GetUtcNow().UtcDateTime - After;
        var stuck = await db.ContentPacks.Where(p => p.Status == PackStatus.Writing && p.UpdatedAt < before).ToListAsync(ct);
        foreach (var p in stuck)
        {
            // Failed first: that is the state from which a pack may be written again, and what the owner sees if this fails too.
            p.Status = PackStatus.Failed;
            p.StatusReason = "Writing was interrupted. Echo is trying again.";
            p.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            queue.Enqueue(new ContentJob("build", p.TopicId, "echo"));
            log.LogWarning("Pack {PackId} was left unfinished; writing it again", p.Id);
        }
        if (!options.Value.AutoBuildOnPick) return stuck.Count;
        var (from, until) = (before.AddDays(-1), before);
        var forgotten = await db.Topics.AsNoTracking().Where(t => t.Status == TopicStatus.Picked && t.DecidedAt >= from && t.DecidedAt < until
            && !db.ContentPacks.Any(p => p.TopicId == t.Id)).Select(t => t.Id).ToListAsync(ct);
        foreach (var id in forgotten) queue.Enqueue(new ContentJob("build", id, "echo"));
        return stuck.Count + forgotten.Count;
    }
}
