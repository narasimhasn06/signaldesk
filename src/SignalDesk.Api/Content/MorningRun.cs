using System.Net;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Api.Endpoints;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Radar;
using SignalDesk.Infrastructure.Telegram;
using SignalDesk.Infrastructure.Topics;

namespace SignalDesk.Api.Content;

public sealed record MorningResult(IReadOnlyList<ShiftDto> Shifts, IReadOnlyList<string> Errors);

/// <summary>
/// The morning shift, one at a time and on its own: it goes on when the caller's connection drops. (28 Dec 2026: n8n's call was cut off
/// after two workspaces, twice, and the third got no topics.) The owner's real workspaces come first, the demo ones after them.
/// </summary>
public sealed class MorningRun(IServiceScopeFactory scopes, IHostApplicationLifetime life, ILogger<MorningRun> log)
{
    private readonly Lock _gate = new();
    private Task<MorningResult>? _running;

    public bool IsRunning { get { lock (_gate) return _running is { IsCompleted: false }; } }

    /// <summary>Starts a run for these workspaces, or joins the one that is going on.</summary>
    public Task<MorningResult> Start(IReadOnlyList<Guid> workspaces, string startedBy)
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false }) return _running;
            return _running = Task.Run(() => RunAsync(workspaces, startedBy, life.ApplicationStopping));
        }
    }

    private async Task<MorningResult> RunAsync(IReadOnlyList<Guid> ids, string startedBy, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var runner = s.GetRequiredService<ShiftRunner>();
        var activity = s.GetRequiredService<IActivityLogger>();
        var cache = runner.NewCache();
        var shifts = new List<ShiftDto>();
        var errors = new List<string>();
        var workspaces = await s.GetRequiredService<SignalDeskDbContext>().Workspaces.AsNoTracking().Where(w => ids.Contains(w.Id)).ToListAsync(ct);
        foreach (var w in workspaces.OrderBy(w => w.Kind == WorkspaceKind.Real ? 0 : 1).ThenBy(w => w.Name))
        {
            string? problem = null;
            try
            {
                var shift = await runner.RunAsync(w, ShiftTrigger.Schedule, startedBy, cache, ct);
                await activity.LogAsync(w.Id, "echo", ActivityActions.ShiftRun,
                    new { shift.Id, status = shift.Status.ToString(), shift.ItemsNew, shift.SourcesFailed, trigger = startedBy == "n8n" ? "schedule" : startedBy }, null, ct);
                // Day 4: topics, and the cards to Telegram for workspaces that want them.
                var topics = await s.GetRequiredService<MorningPipeline>().AfterShiftAsync(w, shift, sendToTelegram: true, null, ct);
                shifts.Add(RadarEndpoints.ToDto(shift, w.Slug) with { Topics = topics });
                if (shift.Status == ShiftStatus.Failed) problem = "No news source could be read.";
                else if (topics?.Notes.FirstOrDefault(n => n.StartsWith("topic build failed", StringComparison.Ordinal)) is { } note) problem = note;
                log.LogInformation("Morning shift for {Workspace}: {Status}, {New} new", w.Slug, shift.Status, shift.ItemsNew);
            }
            catch (ShiftAlreadyRunningException ex) { errors.Add(ex.Message); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Morning shift failed for {Workspace}", w.Slug);
                errors.Add($"{w.Name}: {ex.Message}");
                problem = ex.Message;
            }
            if (problem is not null && w.Kind == WorkspaceKind.Real) await TellAsync(s.GetRequiredService<TelegramClient>(), w, problem, ct);
        }
        await s.GetRequiredService<ChannelHealth>().RunSafelyAsync(ct);
        return new(shifts, errors);
    }

    private async Task TellAsync(TelegramClient telegram, Workspace w, string problem, CancellationToken ct)
    {
        if (!telegram.IsConfigured) return;
        var text = $"⚠️ <b>The morning shift had a problem</b> · {WebUtility.HtmlEncode(w.Name)}\n{WebUtility.HtmlEncode(problem.Length > 300 ? problem[..300] : problem)}\nOpen Today and start a shift by hand.";
        try { await telegram.SendMessageAsync(telegram.OwnerChatId, text, null, ct); }
        catch (HttpRequestException ex) { log.LogWarning("Telegram shift note failed: {Message}", ex.Message); }
    }
}
