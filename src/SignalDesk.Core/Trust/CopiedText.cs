using System.Text.RegularExpressions;
using SignalDesk.Core.Content;

namespace SignalDesk.Core.Trust;

/// <summary>
/// Is one article only another one again? News sites reprint and reword press releases, so two pages can be one source.
/// The test is what a report adds: a fact, a name or somebody's words that the first page doesn't have. Runs of eight words tell a
/// reprint from a rewrite. A rewrite that invents a detail still looks like reporting.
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

    private const RegexOptions Plain = RegexOptions.CultureInvariant;
    private static readonly TimeSpan Limited = TimeSpan.FromSeconds(1);
    private const string Dates = "January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sept|Sep|Oct|Nov|Dec|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday";
    private static readonly Regex Day = new($@"\b({Dates})\b\.?(\s+\d{{1,2}}(st|nd|rd|th)?\b)?|\b\d{{1,2}}(st|nd|rd|th)?\s+({Dates})\b", Plain, Limited);
    private static readonly Regex Spoken = new("[\"“]([^\"“”]{20,})[\"”]", Plain, Limited);
    private static readonly Regex Name = new(@"(?<=[\p{L}\d,;:)]\s+[\(""“]?)\p{Lu}[\p{L}\d]{2,}", Plain, Limited);
    private static readonly Regex Told = new(@"\b(told|confirmed to|statement to|interview with|shared with|spoke to|speaking to)\s+(the\s+)?(?<who>us\b|\p{Lu}[\p{L}\d]*(\s\p{Lu}[\p{L}\d]*)?)", Plain, Limited);

    /// <summary>
    /// Does this sentence of a report hold something the other page doesn't have: a figure, a name, somebody's words, or an answer given to
    /// the outlet itself? Dates and the names of the two sites don't count, because every rewrite has those.
    /// </summary>
    public static bool AddsTo(string quote, string site, string other, string otherSite = "")
    {
        static string Compact(string x) => Quotes.Normalize(x).Replace(" ", "", StringComparison.Ordinal);
        static bool Names(string host, string name) => Compact(SiteRecord.Publisher(host).Split('.')[0]) is { Length: >= 3 } h && Compact(name) is { Length: >= 3 } n
            && (h.Contains(n, StringComparison.Ordinal) || n.Contains(h, StringComparison.Ordinal));
        if (Told.Matches(quote).Any(m => m.Groups["who"].Value == "us" || Names(site, m.Groups["who"].Value))
            && !$" {other} ".Contains($" {Quotes.Normalize(quote)} ", StringComparison.Ordinal)) return true;
        if (Spoken.Matches(quote).Any(m => !SaidThere(m.Groups[1].Value, other))) return true;
        var rest = Day.Replace(quote, " ");
        if (FactNumbers.Unsupported(rest, other).Count > 0) return true;
        var words = other.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return Name.Matches(rest).Any(m => !Names(site, m.Value) && !Names(otherSite, m.Value) && !words.Contains(Quotes.Normalize(m.Value)));
    }

    /// <summary>The words between quotation marks are in the other page too, perhaps shortened: at least half of their runs of four words.</summary>
    private static bool SaidThere(string spoken, string other)
    {
        var w = Quotes.Normalize(spoken).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length < 4) return true;   // a term in quotation marks, not a statement
        var runs = Enumerable.Range(0, w.Length - 3).Select(i => string.Join(' ', w, i, 4)).ToList();
        return runs.Count(r => $" {other} ".Contains($" {r} ", StringComparison.Ordinal)) * 2 >= runs.Count;
    }

    /// <summary>
    /// Marks each report that is no source of its own. The original comes first, then known outlets, so the copy is marked and not the page it
    /// came from. <paramref name="own"/> holds, per page, sentences proven to stand in it that may be new. A report counts when one of them
    /// really is new, also when it quotes the release at length; one that brings nothing new is the same source again, however it is worded.
    /// </summary>
    public static List<SheetPage> Mark(IReadOnlyList<SheetPage> pages, IReadOnlyDictionary<int, string> text, IReadOnlyDictionary<int, List<string>> own)
    {
        var before = new List<SheetPage>();
        var copies = new Dictionary<int, (string From, string Note)>();
        foreach (var p in pages.Where(p => p.Read && p.Role is PageRole.Original or PageRole.Report && text.ContainsKey(p.Number))
            .OrderBy(p => p.Role == PageRole.Original ? 0 : SiteRecord.HasRecord(p.Site) ? 1 : 2).ThenBy(p => p.Number))
        {
            var others = before.Where(b => SiteRecord.Publisher(b.Site) != SiteRecord.Publisher(p.Site)).ToList();
            if (p.Role == PageRole.Report)
                foreach (var b in others)
                {
                    if (own.GetValueOrDefault(p.Number) is { } quotes && quotes.Any(q => AddsTo(q, p.Site, text[b.Number], b.Site))) continue;
                    var copied = Share(text[p.Number], text[b.Number]) >= Limit;
                    if (!copied && b != others[0]) continue;
                    copies[p.Number] = (b.Site, copied ? $"repeats {b.Site} almost word for word" : $"adds nothing to {b.Site}");
                    break;
                }
            before.Add(p);
        }
        return pages.Select(p => copies.TryGetValue(p.Number, out var c) ? p with { CopyOf = c.From, Note = c.Note } : p).ToList();
    }
}
