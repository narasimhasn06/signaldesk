using System.Text.RegularExpressions;
using SignalDesk.Core.Domain;

namespace SignalDesk.Core.Topics;

/// <summary>One factor of a topic's score, as shown on the card: "Sources 18/25 — 3 sources (…), top weight 5".</summary>
public sealed record ScorePart(string Factor, double Points, int Max, string Reason);

/// <summary>What the scorer needs to know about one topic.</summary>
public sealed record TopicFacts(
    DateTime NewestAt,
    IReadOnlyList<string> SourceNames,
    int MaxSourceWeight,
    string Text,
    int? DepthRating,
    string? DepthReason,
    double NoveltyPenalty,
    string? NoveltyReason,
    bool DateUnknown = false);

public sealed record TopicScore(int Score, IReadOnlyList<ScorePart> Parts);

/// <summary>
/// Scores a topic 0–100 from five factors, each worth its workspace weight: recency (newer is higher), sources (more
/// independent sources and a higher source weight), technical depth (an LLM rates 1–5 for the audience), audience fit
/// (the topic mentions the audience's words) and novelty (a penalty when something similar was picked or shown lately).
/// </summary>
public static partial class TopicScoring
{
    public const double WindowHours = 48;

    public static TopicScore Score(TopicFacts f, TopicSettings w, IReadOnlyCollection<string> keywords, DateTime nowUtc)
    {
        var parts = new List<ScorePart>();

        var ageHours = Math.Max(0, (nowUtc - f.NewestAt).TotalHours);
        var recency = Math.Clamp(1 - ageHours / WindowHours, 0, 1);
        // Found now is not published now: without a date a story gets half.
        parts.Add(f.DateUnknown
            ? new("Recency", w.WeightRecency * 0.5, w.WeightRecency, "publication date not found, so half the points")
            : new("Recency", w.WeightRecency * recency, w.WeightRecency, $"newest report {Age(ageHours)}"));

        var names = f.SourceNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var breadth = 0.6 * Math.Min(1.0, (names.Count - 1) / 3.0) + 0.4 * (Math.Clamp(f.MaxSourceWeight, 1, 5) - 1) / 4.0;
        var shown = names.Count <= 3 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(3))} +{names.Count - 3}";
        parts.Add(new("Sources", w.WeightSources * breadth, w.WeightSources,
            $"{names.Count} source{(names.Count == 1 ? "" : "s")} ({shown}), top weight {f.MaxSourceWeight}"));

        var depth = Math.Clamp(f.DepthRating ?? 3, 1, 5);
        var depthReason = f.DepthRating is null
            ? "depth not rated (counted as 3/5)"
            : $"technical depth {depth}/5{(string.IsNullOrWhiteSpace(f.DepthReason) ? "" : $": {f.DepthReason}")}";
        parts.Add(new("Depth", w.WeightDepth * (depth - 1) / 4.0, w.WeightDepth, depthReason));

        var hits = MatchedKeywords(f.Text, keywords);
        parts.Add(new("Audience fit", w.WeightFit * Math.Min(1.0, hits.Count / 3.0), w.WeightFit,
            hits.Count == 0 ? "no audience keywords" : $"mentions {string.Join(", ", hits.Take(5))}"));

        var penalty = Math.Clamp(f.NoveltyPenalty, 0, 1);
        parts.Add(new("Novelty", w.WeightNovelty * (1 - penalty), w.WeightNovelty,
            penalty > 0 ? f.NoveltyReason ?? "seen recently" : "not covered recently"));

        var score = (int)Math.Round(parts.Sum(p => p.Points), MidpointRounding.AwayFromZero);
        return new TopicScore(Math.Clamp(score, 0, 100),
            parts.Select(p => p with { Points = Math.Round(p.Points, 1) }).ToList());
    }

    /// <summary>The keywords found in the text as whole words, in keyword order.</summary>
    public static List<string> MatchedKeywords(string text, IReadOnlyCollection<string> keywords)
    {
        var found = new List<string>();
        foreach (var k in keywords)
        {
            var t = k.Trim();
            if (t.Length == 0) continue;
            var pattern = $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(t)}(?![\p{{L}}\p{{N}}])";
            var limit = TimeSpan.FromMilliseconds(200);
            // "perplexity" is also a measure of language models: a story that writes it in lower case is not about the company.
            if (AlsoWords.Contains(t) && Regex.IsMatch(text, pattern.Replace(Regex.Escape(t), Regex.Escape(t.ToLowerInvariant()), StringComparison.Ordinal), RegexOptions.CultureInvariant, limit)) continue;
            if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, limit))
                found.Add(t);
        }
        return found;
    }

    /// <summary>Product names that are also everyday or technical words.</summary>
    private static readonly HashSet<string> AlsoWords = new(StringComparer.OrdinalIgnoreCase) { "perplexity", "cursor" };

    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "and", "the", "for", "with", "who", "are", "into", "from", "their", "them", "that", "this", "using", "use",
        "adopting", "building", "people", "teams", "india", "indian", "founders", "owners", "about", "what", "they",
    };

    /// <summary>The settings' focus keywords plus the longer words of the brand profile's audience.</summary>
    public static IReadOnlyCollection<string> Keywords(TopicSettings settings, string? audience)
    {
        var set = new List<string>();
        void Add(string w)
        {
            var t = w.Trim().ToLowerInvariant();
            if (t.Length >= 2 && !set.Contains(t)) set.Add(t);
        }
        foreach (var k in settings.FocusKeywords) Add(k);
        foreach (var w in Words().Matches(audience ?? "").Select(m => m.Value))
            if (w.Length >= 4 && !Generic.Contains(w)) Add(w);
        return set;
    }

    [GeneratedRegex(@"[\p{L}\p{N}.#+]+")]
    private static partial Regex Words();

    private static string Age(double hours) =>
        hours < 1 ? "under an hour ago" : hours < 48 ? $"{Math.Round(hours)} h ago" : $"{Math.Round(hours / 24)} days ago";
}

/// <summary>A topic from an earlier build, for the novelty check.</summary>
public sealed record PastTopic(string Title, string TitleKey, float[]? Vector, TopicStatus Status, DateTime When);

public static class Novelty
{
    /// <summary>
    /// Full penalty when a similar topic was picked in the last 14 days (it has been, or is being, posted); half when a
    /// similar card was shown in the last 3 days and not picked. Similar = cosine ≥ vectorThreshold, or near-same titles.
    /// </summary>
    public static (double Penalty, string? Reason) Check(string titleKey, float[]? vector, IEnumerable<PastTopic> past,
        DateTime nowUtc, double vectorThreshold, double titleThreshold)
    {
        (double, string?) result = (0, null);
        foreach (var p in past.OrderByDescending(p => p.When))
        {
            var similar = vector is not null && p.Vector is not null
                ? VectorMath.Cosine(vector, p.Vector) >= vectorThreshold
                : Radar.TitleSimilarity.AreNearDuplicates(titleKey, p.TitleKey, titleThreshold);
            if (!similar) continue;

            var age = nowUtc - p.When;
            if (p.Status == TopicStatus.Picked && age <= TimeSpan.FromDays(14))
                return (1.0, $"like \"{Short(p.Title)}\", picked {p.When:d MMM}");
            if (p.Status is TopicStatus.Card or TopicStatus.Skipped && age <= TimeSpan.FromDays(3) && result.Item1 < 0.5)
                result = (0.5, $"like \"{Short(p.Title)}\", already shown {p.When:d MMM}");
        }
        return result;
    }

    private static string Short(string t) => t.Length <= 60 ? t : t[..57].TrimEnd() + "…";
}
