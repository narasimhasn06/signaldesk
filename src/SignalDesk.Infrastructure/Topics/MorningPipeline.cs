using Microsoft.Extensions.Logging;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Topics;

public sealed record PipelineTopics(int Topics, int Cards, int SentToTelegram, IReadOnlyList<string> Notes);

/// <summary>What follows a shift: build topics, and (for the scheduled run, if the workspace wants it) send the cards to Telegram and by email.</summary>
public sealed class MorningPipeline(SignalDeskDbContext db, TopicBuilder builder, TopicDecisions decisions, Echo.EchoReporter reporter, TimeProvider clock,
    ILogger<MorningPipeline> log)
{
    public async Task<PipelineTopics?> AfterShiftAsync(Workspace workspace, Shift shift, bool sendToTelegram, string? requestId, CancellationToken ct)
    {
        if (shift.Status == ShiftStatus.Failed) return null;
        try
        {
            TopicBuildResult result;
            try { result = await builder.BuildAsync(workspace, shift.Id, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Once more from the start: nothing has been sent yet, and a rebuild replaces what an earlier one stored.
                log.LogWarning(ex, "Topic build failed for {Workspace}, trying again", workspace.Slug);
                db.ChangeTracker.Clear();
                result = await builder.BuildAsync(workspace, shift.Id, ct);
            }
            var sent = 0;
            if (sendToTelegram)
            {
                var settings = await TopicBuilder.SettingsFor(db, workspace.Id, clock.GetUtcNow().UtcDateTime, ct);
                if (settings.SendToTelegram)
                {
                    sent = await decisions.SendCardsAsync(workspace, result.Cards, requestId, ct);
                    if (result.Cards.Count == 0) await decisions.SendNoneAsync(workspace, result.NeedsLook, result.Checked, settings.MinTrust, requestId, ct);
                }
                // By email as well, whatever Telegram did: a problem there must not cost the day's topics.
                await reporter.EmailTopicsAsync(workspace, ct);
            }
            return new PipelineTopics(result.Topics, result.Cards.Count, sent, result.Notes);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // A topic problem must not turn a good shift into a failed request: the news is stored, topics can be rebuilt.
            log.LogError(ex, "Topic build failed for {Workspace}", workspace.Slug);
            return new PipelineTopics(0, 0, 0, [$"topic build failed: {ex.GetBaseException().Message}"]);
        }
    }
}
