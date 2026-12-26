using SignalDesk.Core.Radar;

namespace SignalDesk.Core.Topics;

/// <summary>One news item as the clustering sees it.</summary>
public sealed record ClusterItem(string TitleKey, float[]? Vector, int Weight, DateTime PublishedAt, string? Repository = null);

/// <summary>
/// Groups news items that report the same story. Each item joins the most similar existing group when the similarity
/// reaches the threshold, otherwise it starts a new one. With embeddings the item is compared to the group's mean vector
/// (cosine); without them, to the group's titles (shared key words). Higher-weight, newer items are placed first so they
/// seed the groups. Two different code repositories are never one story, however alike their descriptions read.
/// </summary>
public static class TopicClustering
{
    public static IReadOnlyList<IReadOnlyList<int>> Cluster(IReadOnlyList<ClusterItem> items, double vectorThreshold, double titleThreshold)
    {
        var order = Enumerable.Range(0, items.Count)
            .OrderByDescending(i => items[i].Weight)
            .ThenByDescending(i => items[i].PublishedAt)
            .ThenBy(i => i)
            .ToList();

        var groups = new List<List<int>>();
        var sums = new List<float[]?>();

        foreach (var i in order)
        {
            var item = items[i];
            var best = -1;
            var bestScore = double.MinValue;
            for (var g = 0; g < groups.Count; g++)
            {
                if (item.Repository is not null && groups[g].Any(m => items[m].Repository is { } r && r != item.Repository)) continue;
                var score = Similarity(item, groups[g], sums[g], items, vectorThreshold, titleThreshold);
                if (score > bestScore) { bestScore = score; best = g; }
            }

            if (best >= 0 && bestScore >= 1.0)
            {
                groups[best].Add(i);
                sums[best] = Add(sums[best], item.Vector);
            }
            else
            {
                groups.Add([i]);
                sums.Add(item.Vector is null ? null : (float[])item.Vector.Clone());
            }
        }
        return groups;
    }

    /// <summary>"github.com/owner/name" when the link points into a repository; null for any other page.</summary>
    public static string? RepositoryOf(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var host = u.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        if (host is not ("github.com" or "gitlab.com")) return null;
        var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || NotOwners.Contains(parts[0])) return null;
        return $"{host}/{parts[0]}/{parts[1]}".ToLowerInvariant();
    }

    private static readonly HashSet<string> NotOwners = new(StringComparer.OrdinalIgnoreCase)
        { "blog", "features", "topics", "trending", "orgs", "marketplace", "sponsors", "collections", "about", "explore" };

    /// <summary>Similarity scaled so that 1.0 means "at the threshold": cosine for vectors, title Jaccard otherwise.</summary>
    private static double Similarity(ClusterItem item, List<int> group, float[]? sum, IReadOnlyList<ClusterItem> items,
        double vectorThreshold, double titleThreshold)
    {
        if (item.Vector is not null && sum is not null)
            return VectorMath.Cosine(item.Vector, sum) / vectorThreshold;

        var best = 0.0;
        foreach (var m in group)
        {
            var other = items[m];
            if (TitleSimilarity.AreNearDuplicates(item.TitleKey, other.TitleKey, titleThreshold)) return 1.0;
            best = Math.Max(best, TitleSimilarity.Jaccard(item.TitleKey, other.TitleKey) / titleThreshold);
        }
        return Math.Min(best, 0.99);
    }

    private static float[]? Add(float[]? sum, float[]? v)
    {
        if (v is null) return sum;
        if (sum is null) return (float[])v.Clone();
        if (sum.Length != v.Length) return sum;
        for (var k = 0; k < v.Length; k++) sum[k] += v[k];
        return sum;
    }
}
