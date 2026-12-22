namespace SignalDesk.Core.Radar;

/// <summary>
/// Gemini's grounded answer lists stories, but only the grounding sources are links Google Search really returned.
/// A story is kept when its link matches a grounding source exactly, or when exactly one grounding source shares its
/// site (then that real link is used). Everything else is dropped, so a made-up link never reaches the news list.
/// </summary>
public static class GroundedSearchMatcher
{
    public static IReadOnlyList<CollectedItem> Match(IReadOnlyList<CollectedItem> answered, IReadOnlyList<string> groundingUrls)
    {
        var real = groundingUrls
            .Select(u => (Raw: u, Canon: UrlCanonicalizer.Canonicalize(u)))
            .Where(x => x.Canon is not null)
            .GroupBy(x => x.Canon!, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
        var byCanon = real.ToDictionary(x => x.Canon!, x => x.Raw, StringComparer.Ordinal);
        var byHost = real.GroupBy(x => UrlCanonicalizer.HostOf(x.Canon!), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Raw).ToList(), StringComparer.Ordinal);

        var kept = new List<CollectedItem>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in answered)
        {
            var canon = UrlCanonicalizer.Canonicalize(item.Url);
            if (canon is null) continue;

            string? link = null;
            if (byCanon.TryGetValue(canon, out var exact)) link = exact;
            else if (byHost.TryGetValue(UrlCanonicalizer.HostOf(canon), out var sameSite) && sameSite.Count == 1) link = sameSite[0];

            if (link is not null && used.Add(UrlCanonicalizer.Canonicalize(link)!))
                kept.Add(item with { Url = link });
        }
        return kept;
    }
}
