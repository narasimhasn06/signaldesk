using SignalDesk.Core.Domain;

namespace SignalDesk.Core.Radar;

/// <summary>A collected item that passed the filters, ready for the duplicate check.</summary>
public sealed record AcceptedItem(CollectedItem Item, string CanonicalUrl, string TitleKey, DateTime PublishedAt);

public sealed record DedupeResult(IReadOnlyList<NewsItem> Added, IReadOnlyList<NewsItem> Updated, int Merged);

/// <summary>
/// Merges a shift's accepted items into the workspace's recent news: the same canonical URL, or a near-same
/// title published within the window, becomes one item whose source list grows. Higher-weight sources are
/// placed first, so the item keeps the original (vendor) link and title when a news site repeats it.
/// </summary>
public static class NewsDeduper
{
    public static DedupeResult Merge(IReadOnlyList<NewsItem> recent, IReadOnlyList<AcceptedItem> accepted,
        Guid workspaceId, Guid shiftId, DateTime nowUtc, TimeSpan window, double titleThreshold)
    {
        var pool = new List<NewsItem>(recent);
        var byUrl = new Dictionary<string, NewsItem>(StringComparer.Ordinal);
        foreach (var n in recent) byUrl.TryAdd(n.CanonicalUrl, n);

        var added = new List<NewsItem>();
        var updated = new HashSet<NewsItem>(ReferenceEqualityComparer.Instance);
        var merged = 0;

        var ordered = accepted
            .OrderByDescending(a => a.Item.SourceWeight)
            .ThenBy(a => a.PublishedAt)
            .ThenBy(a => a.CanonicalUrl, StringComparer.Ordinal);

        foreach (var a in ordered)
        {
            var match = byUrl.GetValueOrDefault(a.CanonicalUrl)
                ?? pool.FirstOrDefault(p =>
                    (p.PublishedAt - a.PublishedAt).Duration() <= window &&
                    TitleSimilarity.AreNearDuplicates(p.TitleKey, a.TitleKey, titleThreshold));

            if (match is not null)
            {
                merged++;
                if (!match.SourceNames.Contains(a.Item.SourceName, StringComparer.OrdinalIgnoreCase))
                {
                    match.SourceNames.Add(a.Item.SourceName);
                    match.SourceCount = match.SourceNames.Count;
                }
                match.MaxSourceWeight = Math.Max(match.MaxSourceWeight, a.Item.SourceWeight);
                // Keep the other site's link: topic cards show one link per site.
                if (a.CanonicalUrl != match.CanonicalUrl && match.AlsoUrls.Count < MaxAlsoUrls &&
                    !match.AlsoUrls.Any(u => UrlCanonicalizer.Canonicalize(u) == a.CanonicalUrl))
                {
                    match.AlsoUrls.Add(Trim(a.Item.Url.Trim(), 1000));
                    if (!added.Contains(match)) updated.Add(match);
                }
                if (string.IsNullOrWhiteSpace(match.Summary) && !string.IsNullOrWhiteSpace(a.Item.Summary))
                    match.Summary = Trim(a.Item.Summary, 1000);
                if (!added.Contains(match)) updated.Add(match);
                byUrl.TryAdd(a.CanonicalUrl, match);
                continue;
            }

            var item = new NewsItem
            {
                WorkspaceId = workspaceId,
                ShiftId = shiftId,
                Title = Trim(a.Item.Title, 400),
                Summary = Trim(a.Item.Summary ?? "", 1000),
                Url = Trim(a.Item.Url.Trim(), 1000),
                CanonicalUrl = a.CanonicalUrl,
                TitleKey = Trim(a.TitleKey, 400),
                PublishedAt = a.PublishedAt,
                FirstSeenAt = nowUtc,
                SourceNames = [a.Item.SourceName],
                SourceCount = 1,
                MaxSourceWeight = a.Item.SourceWeight,
                Origin = a.Item.SourceKind,
            };
            added.Add(item);
            pool.Add(item);
            byUrl[a.CanonicalUrl] = item;
        }

        return new DedupeResult(added, [.. updated], merged);
    }

    private const int MaxAlsoUrls = 5;

    private static string Trim(string text, int max)
    {
        var t = Storable(text).Trim();
        return t.Length <= max ? t : Storable(t[..(max - 1)]).TrimEnd() + "…";
    }

    /// <summary>Without what Postgres text can't hold: a zero character, or half of an emoji (also when a cut goes through one).</summary>
    public static string Storable(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) sb.Append(text[i]).Append(text[++i]);
            else if (text[i] != '\0' && !char.IsSurrogate(text[i])) sb.Append(text[i]);
        }
        return sb.ToString();
    }
}
