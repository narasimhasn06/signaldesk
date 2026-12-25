namespace SignalDesk.Core.Metrics;

/// <summary>A published story: how much of each scoring factor it had (0-1) and its views per channel.</summary>
public sealed record MeasuredStory(IReadOnlyList<double> Factors, IReadOnlyDictionary<string, long> Views);

public sealed record WeightAdvice(IReadOnlyList<int> Weights, string Reason);

/// <summary>
/// Day 12: compares what the published stories had in common with how they did, and moves the scoring weights a little. It is
/// careful on purpose, because a handful of posts proves little: at least eight stories, a clear link, two points a week, and never
/// more than ten points from the owner's own weights.
/// </summary>
public static class WeightLearning
{
    public static readonly string[] Factors = ["Recency", "Sources", "Depth", "Audience fit", "Novelty"];
    public const int MinStories = 8;
    public const double ClearLink = 0.5;
    public const int Step = 2;
    public const int MaxDrift = 10;

    public static WeightAdvice Advise(IReadOnlyList<MeasuredStory> stories, IReadOnlyList<int> now, IReadOnlyList<int> owner)
    {
        if (stories.Count < MinStories)
            return new(now, $"Nothing changed: {stories.Count} of the {MinStories} measured stories needed so far.");
        var results = Results(stories);
        var links = Factors.Select((_, i) => Correlation(stories.Select(s => s.Factors[i]).ToList(), results)).ToList();
        int? up = null, down = null;
        for (var i = 0; i < Factors.Length; i++)
        {
            if (links[i] is not { } r) continue;
            if (r >= ClearLink && now[i] + Step <= Math.Min(100, owner[i] + MaxDrift) && (up is null || r > links[up.Value])) up = i;
        }
        for (var i = 0; i < Factors.Length; i++)
        {
            if (i == up || now[i] - Step < Math.Max(0, owner[i] - MaxDrift)) continue;
            // The points come from the factor that says least about the result; one that never varied counts as saying nothing.
            if (down is null || (links[i] ?? 0) < (links[down.Value] ?? 0)) down = i;
        }
        if (up is null || down is null)
            return new(now, $"Nothing changed: across {stories.Count} stories, no factor clearly goes with more views, or it is already at its limit.");
        var after = now.ToArray();
        after[up.Value] += Step;
        after[down.Value] -= Step;
        return new(after, $"{Factors[up.Value]} +{Step}, {Factors[down.Value]} -{Step}: across {stories.Count} stories, the ones with more views scored higher on {Factors[up.Value].ToLowerInvariant()}.");
    }

    /// <summary>
    /// Each story's result: its place among the stories of the same channel (0 = fewest views, 1 = most), averaged over its channels.
    /// Places, not views, so one lucky post doesn't decide and channels of different size can be compared.
    /// </summary>
    public static List<double> Results(IReadOnlyList<MeasuredStory> stories)
    {
        var channels = stories.SelectMany(s => s.Views.Keys).Distinct().ToDictionary(c => c, c => stories.Where(s => s.Views.ContainsKey(c)).Select(s => s.Views[c]).ToList());
        return stories.Select(s => s.Views.Count == 0 ? 0.5 : s.Views.Average(v =>
        {
            var all = channels[v.Key];
            return all.Count < 2 ? 0.5 : (all.Count(x => x < v.Value) + (all.Count(x => x == v.Value) - 1) / 2.0) / (all.Count - 1);
        })).ToList();
    }

    /// <summary>Pearson's r, or null when one side never varies.</summary>
    public static double? Correlation(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        var (ma, mb) = (a.Average(), b.Average());
        double ab = 0, aa = 0, bb = 0;
        for (var i = 0; i < a.Count; i++)
        {
            ab += (a[i] - ma) * (b[i] - mb);
            aa += (a[i] - ma) * (a[i] - ma);
            bb += (b[i] - mb) * (b[i] - mb);
        }
        return aa < 1e-9 || bb < 1e-9 ? null : ab / Math.Sqrt(aa * bb);
    }
}
