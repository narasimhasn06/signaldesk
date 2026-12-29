namespace SignalDesk.Core.Trust;

/// <summary>
/// Is one article mostly the text of another? News sites reprint press releases and each other, so two pages can be one source.
/// Compares runs of eight words: a report in its own words shares only its quotes, a reprint shares most of itself.
/// A release told again in new words is not found this way.
/// </summary>
public static class CopiedText
{
    public const int Run = 8;
    /// <summary>From this share of its own text on, an article is a copy. Quoting a few sentences stays well below.</summary>
    public const double Limit = 0.4;
    /// <summary>A text with fewer runs than this is too short to judge.</summary>
    public const int MinRuns = 40;

    /// <summary>The share (0-1) of the article's text that stands in the other one word for word. Both normalized (<see cref="Quotes.Normalize"/>).</summary>
    public static double Share(string article, string other)
    {
        var mine = Runs(article);
        return mine.Count < MinRuns ? 0 : (double)mine.Count(Runs(other).Contains) / mine.Count;
    }

    private static HashSet<string> Runs(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + Run <= words.Length; i++) set.Add(string.Join(' ', words, i, Run));
        return set;
    }

    /// <summary>
    /// Marks each report that repeats a page of another publisher. The original comes first, then known outlets, so the copy is
    /// marked and not the page it came from.
    /// </summary>
    public static List<SheetPage> Mark(IReadOnlyList<SheetPage> pages, IReadOnlyDictionary<int, string> text)
    {
        var before = new List<SheetPage>();
        var copies = new Dictionary<int, string>();
        foreach (var p in pages.Where(p => p.Read && p.Role is PageRole.Original or PageRole.Report && text.ContainsKey(p.Number))
            .OrderBy(p => p.Role == PageRole.Original ? 0 : SiteRecord.HasRecord(p.Site) ? 1 : 2).ThenBy(p => p.Number))
        {
            if (p.Role == PageRole.Report && before.FirstOrDefault(b => SiteRecord.Publisher(b.Site) != SiteRecord.Publisher(p.Site)
                && Share(text[p.Number], text[b.Number]) >= Limit) is { } from) copies[p.Number] = from.Site;
            before.Add(p);
        }
        return pages.Select(p => copies.TryGetValue(p.Number, out var from) ? p with { CopyOf = from, Note = $"repeats {from} almost word for word" } : p).ToList();
    }
}
