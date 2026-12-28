using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Echo;

/// <summary>The task Echo is on right now. AI calls made anywhere inside it add their tokens here.</summary>
public sealed class WorkSession
{
    public Guid Id { get; } = Guid.NewGuid();
    private long _in, _out;
    private int _calls, _searches;
    private readonly Lock _money = new();
    private decimal _extra;
    /// <summary>What stronger models cost on top of the everyday model's price.</summary>
    public decimal ExtraUsd { get { lock (_money) return _extra; } }
    public long TokensIn => Interlocked.Read(ref _in);
    public long TokensOut => Interlocked.Read(ref _out);
    public int Calls => Volatile.Read(ref _calls);
    public int Searches => Volatile.Read(ref _searches);

    public void Add(long tokensIn, long tokensOut, bool search, decimal extraUsd = 0)
    {
        if (extraUsd != 0) lock (_money) _extra += extraUsd;
        Interlocked.Add(ref _in, tokensIn);
        Interlocked.Add(ref _out, tokensOut);
        Interlocked.Increment(ref _calls);
        if (search) Interlocked.Increment(ref _searches);
    }
}

public static class WorkMeter
{
    private static readonly AsyncLocal<WorkSession?> Session = new();
    public static WorkSession? Current { get => Session.Value; internal set => Session.Value = value; }

    /// <summary>Reads the token counts Gemini puts in every answer (usageMetadata). Thinking tokens are billed as output.</summary>
    public static void Gemini(JsonElement answer, bool search = false, Func<long, long, decimal>? extraUsd = null)
    {
        if (Current is not { } s) return;
        long N(JsonElement u, string k) => u.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
        if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("usageMetadata", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            var (i, o) = (N(u, "promptTokenCount") + N(u, "toolUsePromptTokenCount"), N(u, "candidatesTokenCount") + N(u, "thoughtsTokenCount"));
            s.Add(i, o, search, extraUsd?.Invoke(i, o) ?? 0);
        }
        else s.Add(0, 0, search);
    }
}

/// <summary>
/// Day 11: Echo's timesheet. Runs a piece of work, notes when it started and ended, and writes what the AI in it cost to
/// cost_entries. Work started inside other work belongs to the outer task. Keeping the timesheet never breaks the work itself.
/// </summary>
public sealed class WorkLog(IServiceScopeFactory scopes, IOptions<AiOptions> ai, TimeProvider clock, ILogger<WorkLog> log)
{
    public Task RunAsync(Guid workspaceId, string task, string title, Guid? packId, Func<Task> work) =>
        RunAsync(workspaceId, task, title, packId, async () => { await work(); return true; });

    public async Task<T> RunAsync<T>(Guid workspaceId, string task, string title, Guid? packId, Func<Task<T>> work)
    {
        if (WorkMeter.Current is not null) return await work();
        var session = new WorkSession();
        WorkMeter.Current = session;   // flows into everything awaited below, and only there
        var started = clock.GetUtcNow().UtcDateTime;
        var ok = false;
        try
        {
            var result = await work();
            ok = true;
            return result;
        }
        finally
        {
            WorkMeter.Current = null;
            await SaveAsync(session, workspaceId, task, title, packId, started, ok);
        }
    }

    private async Task SaveAsync(WorkSession s, Guid workspaceId, string task, string title, Guid? packId, DateTime started, bool ok)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
            var now = clock.GetUtcNow().UtcDateTime;
            db.WorkEntries.Add(new WorkEntry
            {
                Id = s.Id, WorkspaceId = workspaceId, Task = task, Title = title.Length > 200 ? title[..199] + "…" : title, PackId = packId,
                StartedAt = started, FinishedAt = now, Succeeded = ok, AiCalls = s.Calls,
            });
            if (s.TokensIn + s.TokensOut > 0)
                db.CostEntries.Add(new CostEntry
                {
                    WorkspaceId = workspaceId, PackId = packId, WorkEntryId = s.Id, Provider = "gemini", Item = $"{s.Calls} call{(s.Calls == 1 ? "" : "s")}",
                    Units = s.TokensIn + s.TokensOut, Unit = "tokens", EstimatedUsd = Math.Round(ai.Value.Gemini.Usd(s.TokensIn, s.TokensOut) + s.ExtraUsd, 4), CreatedAt = now,
                });
            if (s.Searches > 0)
            {
                var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
                var before = (int)await db.CostEntries.Where(c => c.Unit == "searches" && c.CreatedAt >= month).SumAsync(c => c.Units);
                db.CostEntries.Add(new CostEntry
                {
                    WorkspaceId = workspaceId, PackId = packId, WorkEntryId = s.Id, Provider = "gemini", Item = "Google Search",
                    Units = s.Searches, Unit = "searches", EstimatedUsd = ai.Value.Gemini.SearchUsd(before, s.Searches), CreatedAt = now,
                });
            }
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) { log.LogWarning(ex, "Timesheet line for {Task} not saved", task); }
    }
}
