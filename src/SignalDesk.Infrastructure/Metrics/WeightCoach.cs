using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Core.Metrics;
using SignalDesk.Core.Topics;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Echo;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Topics;

namespace SignalDesk.Infrastructure.Metrics;

/// <summary>Day 12: once a week (Mondays 08:30, before the report) looks at what did well and moves the scoring weights a little (<see cref="WeightLearning"/>).</summary>
public sealed class WeightCoach(SignalDeskDbContext db, EchoDesk desk, IActivityLogger activity, TimeProvider clock, ILogger<WeightCoach> log)
{
    public static readonly TimeOnly At = new(8, 30);
    public const int Days = 90;
    /// <summary>Stories are compared by their first numbers after two days, so an older post has no head start.</summary>
    public static readonly TimeSpan Settled = TimeSpan.FromHours(47);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task RunDueAsync(CancellationToken ct)
    {
        foreach (var w in await db.Workspaces.AsNoTracking().Where(w => w.Kind == WorkspaceKind.Real && w.NewsShift).ToListAsync(ct))
        {
            try
            {
                var monday = LocalTime.Monday(DateOnly.FromDateTime(LocalTime.ToLocal(Now, w.Timezone)));
                var due = LocalTime.ToUtc(monday, At, w.Timezone);
                if (Now < due || Now - due > TimeSpan.FromHours(24) || await db.WeightReviews.AnyAsync(r => r.WorkspaceId == w.Id && r.At >= due, ct)) continue;
                if (await db.TopicSettings.AnyAsync(s => s.WorkspaceId == w.Id && !s.LearnWeights, ct)) continue;
                await ReviewAsync(w, "echo", null, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                db.ChangeTracker.Clear();
                log.LogWarning("Scoring review for {Workspace} failed: {Message}", w.Slug, ex.Message);
            }
        }
    }

    public async Task<WeightReview> ReviewAsync(Workspace w, string actor, string? requestId, CancellationToken ct)
    {
        var now = Now;
        var s = await TopicBuilder.SettingsFor(db, w.Id, now, ct);
        var before = s.Weights();
        var owner = s.OwnerWeights ?? [.. before];
        var stories = await StoriesAsync(w, ct);
        var advice = WeightLearning.Advise(stories, before, owner);
        var review = new WeightReview { WorkspaceId = w.Id, At = now, Before = [.. before], After = [.. advice.Weights], Stories = stories.Count, Reason = advice.Reason };
        var changed = !advice.Weights.SequenceEqual(before);
        if (changed)
        {
            s.OwnerWeights = owner;
            s.SetWeights(advice.Weights);
            s.UpdatedAt = now;
        }
        db.WeightReviews.Add(review);
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(w.Id, actor, ActivityActions.WeightsReviewed, new { changed, before, after = advice.Weights, stories = stories.Count }, requestId, ct);
        return review;
    }

    /// <summary>Published stories with a score breakdown and numbers that have settled.</summary>
    public async Task<List<MeasuredStory>> StoriesAsync(Workspace w, CancellationToken ct)
    {
        var now = Now;
        // Without YouTube: its policies don't allow its numbers to be used for a new score.
        var rows = await (from p in desk.Live(w.Id, now.AddDays(-Days), now).Where(p => p.Channel != ContentChannel.YouTube)
                          join k in db.ContentPacks.AsNoTracking() on p.PackId equals k.Id
                          join t in db.Topics.AsNoTracking() on k.TopicId equals t.Id
                          select new { p.Id, p.PackId, p.Channel, LiveAt = p.PublicAt ?? p.CreatedAt, t.Breakdown }).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var readings = (await db.MetricReadings.AsNoTracking().Where(m => ids.Contains(m.PublicationId) && m.Views != null).ToListAsync(ct)).ToLookup(m => m.PublicationId);
        var stories = new List<MeasuredStory>();
        foreach (var pack in rows.GroupBy(r => r.PackId))
        {
            if (Factors(pack.First().Breakdown) is not { } factors) continue;
            var views = new Dictionary<string, long>();
            foreach (var r in pack)
                if (readings[r.Id].Where(m => m.ReadAt - r.LiveAt >= Settled).MinBy(m => m.ReadAt) is { } m) views[EchoDesk.Channel(r.Channel)] = m.Views!.Value;
            if (views.Count > 0) stories.Add(new MeasuredStory(factors, views));
        }
        return stories;
    }

    private static List<double>? Factors(string breakdown)
    {
        try
        {
            var parts = JsonSerializer.Deserialize<List<ScorePart>>(breakdown, Json) ?? [];
            var list = WeightLearning.Factors.Select(f => parts.FirstOrDefault(p => p.Factor == f)).Select(p => p is { Max: > 0 } ? p.Points / p.Max : (double?)null).ToList();
            return list.Any(x => x is null) ? null : [.. list.Select(x => x!.Value)];
        }
        catch (JsonException) { return null; }
    }
}
