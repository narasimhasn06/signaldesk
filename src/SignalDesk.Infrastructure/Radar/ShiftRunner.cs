using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Radar;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Radar;

/// <summary>What one source did in one shift (stored in shifts.details and shown on the Today page).</summary>
public sealed record SourceRun(Guid SourceId, string Name, string Kind, string Status, int Fetched, int Kept, string? Error, long Ms);

/// <summary>shifts.details as JSON.</summary>
public sealed record ShiftDetails(IReadOnlyList<SourceRun> Sources, IReadOnlyDictionary<string, int> Filtered)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static ShiftDetails Read(string json)
    {
        try { return JsonSerializer.Deserialize<ShiftDetails>(json, Json) ?? Empty; }
        catch (JsonException) { return Empty; }
    }
    public static readonly ShiftDetails Empty = new([], new Dictionary<string, int>());
}

public sealed class ShiftAlreadyRunningException(string workspace) : Exception($"A shift is already running for {workspace}.");

/// <summary>
/// Echo's morning shift for one workspace: run every enabled source (in parallel, each with its own timeout, a failure
/// stops only that source), drop old, sponsored and banned items, merge duplicates with the news of the last 72 hours,
/// store the rest, and record what happened in the shift row.
/// </summary>
public sealed class ShiftRunner(SignalDeskDbContext db, IEnumerable<INewsCollector> collectors, IHttpClientFactory http,
    IOptions<RadarOptions> options, TimeProvider clock, ILogger<ShiftRunner> log, Echo.WorkLog work)
{
    private readonly Dictionary<SourceKind, INewsCollector> _collectors = collectors.ToDictionary(c => c.Kind);

    /// <summary>One cache per run, so several workspaces in one scheduled run share downloads.</summary>
    public FetchCache NewCache() => new(http);

    public async Task<Shift> RunAsync(Workspace workspace, ShiftTrigger trigger, string startedBy, FetchCache? cache = null,
        CancellationToken ct = default)
    {
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;

        var staleBefore = now.AddMinutes(-o.StaleShiftMinutes);
        if (await db.Shifts.AnyAsync(s => s.WorkspaceId == workspace.Id && s.Status == ShiftStatus.Running && s.StartedAt > staleBefore, ct))
            throw new ShiftAlreadyRunningException(workspace.Name);
        // A shift that a restart or a lost connection cut off stays "running" for ever: close it.
        await db.Shifts.Where(s => s.WorkspaceId == workspace.Id && s.Status == ShiftStatus.Running)
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.Status, ShiftStatus.Failed).SetProperty(s => s.FinishedAt, now), ct);

        var shift = new Shift { WorkspaceId = workspace.Id, Trigger = trigger, StartedBy = startedBy, StartedAt = now };
        db.Shifts.Add(shift);
        await db.SaveChangesAsync(ct);
        log.LogInformation("Shift {ShiftId} started for {Workspace} ({Trigger})", shift.Id, workspace.Slug, trigger);
        return await work.RunAsync(workspace.Id, WorkTasks.News, trigger == ShiftTrigger.Schedule ? "Morning shift" : "Shift started by hand", null,
            async () =>
            {
                try { return await CollectAsync(workspace, shift, now, cache, ct); }
                catch (Exception)
                {
                    // Closed at once: a shift left "running" kept the backup waiting for 15 minutes (31 Dec 2026). What could not be saved is let go,
                    // so that it can't spoil the next save.
                    db.ChangeTracker.Clear();
                    var ended = clock.GetUtcNow().UtcDateTime;
                    await db.Shifts.Where(s => s.Id == shift.Id && s.Status == ShiftStatus.Running)
                        .ExecuteUpdateAsync(x => x.SetProperty(s => s.Status, ShiftStatus.Failed).SetProperty(s => s.FinishedAt, ended), CancellationToken.None);
                    throw;
                }
            });
    }

    private async Task<Shift> CollectAsync(Workspace workspace, Shift shift, DateTime now, FetchCache? cache, CancellationToken ct)
    {
        var o = options.Value;
        var profile = await db.BrandProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.WorkspaceId == workspace.Id, ct);
        var sources = await db.Sources.Where(s => s.WorkspaceId == workspace.Id && s.Enabled).OrderBy(s => s.Name).ToListAsync(ct);
        var context = new CollectContext(workspace, profile, now, cache ?? NewCache());

        // 1. Collect, each source on its own.
        var outcomes = new (Source Source, string Status, IReadOnlyList<CollectedItem> Items, string? Error, long Ms)[sources.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, sources.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.MaxParallelSources), CancellationToken = ct },
            async (i, token) => { outcomes[i] = await CollectOneAsync(sources[i], context, token); });

        // 2. Filter.
        var banned = profile?.BannedTopics ?? [];
        var sites = await db.TopicSettings.AsNoTracking().Where(s => s.WorkspaceId == workspace.Id).Select(s => new { s.AllowedSites, s.BlockedSites }).SingleOrDefaultAsync(ct);
        var maxAge = TimeSpan.FromHours(o.MaxAgeHours);
        var filtered = new Dictionary<string, int>();
        var accepted = new List<AcceptedItem>();
        var runs = new List<SourceRun>();
        var fetched = 0;

        foreach (var (source, status, items, error, ms) in outcomes)
        {
            fetched += items.Count;
            var kept = 0;
            foreach (var raw in items)
            {
                var item = raw with { SourceName = source.Name, SourceWeight = source.Weight, SourceKind = source.Kind };
                var reason = NewsFilters.Check(item, now, maxAge, banned, source.RequireAiKeywords,
                    allowUndated: source.Kind == SourceKind.GroundedSearch, out var publishedAt);
                if (reason == DropReason.None && sites is not null && !SiteRules.Allows(item.Url, sites.AllowedSites, sites.BlockedSites)) reason = DropReason.BlockedSite;
                var address = UrlCanonicalizer.Canonicalize(item.Url);
                if (reason == DropReason.None && (address is null || address.Length > 1000)) reason = DropReason.Invalid;
                if (reason != DropReason.None)
                {
                    var key = reason.ToString();
                    filtered[key] = filtered.GetValueOrDefault(key) + 1;
                    continue;
                }
                accepted.Add(new AcceptedItem(item, address!, TitleSimilarity.Normalize(item.Title), publishedAt));
                kept++;
            }
            runs.Add(new SourceRun(source.Id, source.Name, source.Kind.ToString(), status, items.Count, kept, error, ms));

            source.LastRunAt = now;
            source.LastStatus = status;
            source.LastError = error;
            source.LastItemCount = items.Count;
            source.ConsecutiveFailures = status == "failed" ? source.ConsecutiveFailures + 1 : status == "ok" ? 0 : source.ConsecutiveFailures;
        }

        // 3. Merge duplicates with what the last 72 hours already hold, then store.
        var window = TimeSpan.FromHours(o.DedupeWindowHours);
        var since = now - window - maxAge;
        // Also anything older under the same address: a search result is dated back to its page's real day, and an address is stored only once.
        var urls = accepted.Select(a => a.CanonicalUrl).Distinct().ToList();
        var recent = await db.NewsItems.Where(n => n.WorkspaceId == workspace.Id && (n.PublishedAt >= since || urls.Contains(n.CanonicalUrl))).ToListAsync(ct);
        var result = NewsDeduper.Merge(recent, accepted, workspace.Id, shift.Id, now, window, o.TitleSimilarityThreshold);
        db.NewsItems.AddRange(result.Added);

        var failed = runs.Count(r => r.Status == "failed");
        var skipped = runs.Count(r => r.Status == "skipped");
        var attempted = runs.Count - skipped;

        shift.SourcesTotal = runs.Count;
        shift.SourcesFailed = failed;
        shift.SourcesSkipped = skipped;
        shift.ItemsFetched = fetched;
        shift.ItemsFiltered = filtered.Values.Sum();
        shift.ItemsNew = result.Added.Count;
        shift.ItemsMerged = result.Merged;
        shift.Status = attempted == 0 || failed == attempted ? ShiftStatus.Failed : failed > 0 ? ShiftStatus.Partial : ShiftStatus.Succeeded;
        shift.FinishedAt = clock.GetUtcNow().UtcDateTime;
        shift.Details = JsonSerializer.Serialize(new ShiftDetails(runs, filtered), ShiftDetails.Json);

        // Not cancellable: the shift row must not stay "running" because a client went away.
        await db.SaveChangesAsync(CancellationToken.None);
        log.LogInformation("Shift {ShiftId} {Status}: {Fetched} fetched, {New} new, {Merged} merged, {Filtered} filtered, {Failed}/{Total} sources failed",
            shift.Id, shift.Status, fetched, shift.ItemsNew, shift.ItemsMerged, shift.ItemsFiltered, failed, runs.Count);
        return shift;
    }

    private async Task<(Source, string, IReadOnlyList<CollectedItem>, string?, long)> CollectOneAsync(Source source, CollectContext context, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (!_collectors.TryGetValue(source.Kind, out var collector))
            return (source, "skipped", Array.Empty<CollectedItem>(), $"No collector for {source.Kind}", 0);

        var o = options.Value;
        var seconds = source.Kind == SourceKind.GroundedSearch ? o.GroundedSearchTimeoutSeconds : o.PerSourceTimeoutSeconds;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            var items = await collector.CollectAsync(source, context, timeout.Token);
            return (source, "ok", items, null, sw.ElapsedMilliseconds);
        }
        catch (SourceSkippedException ex)
        {
            return (source, "skipped", Array.Empty<CollectedItem>(), ex.Message, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Source {Source} timed out after {Seconds}s", source.Name, seconds);
            return (source, "failed", Array.Empty<CollectedItem>(), $"Timed out after {seconds} s", sw.ElapsedMilliseconds);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Source {Source} failed", source.Name);
            var message = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
            return (source, "failed", Array.Empty<CollectedItem>(), message, sw.ElapsedMilliseconds);
        }
    }
}
