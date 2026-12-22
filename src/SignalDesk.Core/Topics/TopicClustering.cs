using SignalDesk.Core.Radar;

namespace SignalDesk.Core.Topics;

/// <summary>One news item as the clustering sees it.</summary>
public sealed record ClusterItem(string TitleKey, float[]? Vector, int Weight, DateTime PublishedAt);

/// <summary>
/// Groups news items that report the same story. Each item joins the most similar existing group when the similarity
/// reaches the threshold, otherwise it starts a new one. With embeddings the item is compared to the group's mean vector
/// (cosine); without them, to the group's titles (shared key words). Higher-weight, newer items are placed first so they
/// seed the groups.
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
