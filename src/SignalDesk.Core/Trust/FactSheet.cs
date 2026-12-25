using System.Text;
using SignalDesk.Core.Content;

namespace SignalDesk.Core.Trust;

/// <summary>What a page is to the story. Discussion pages (Hacker News, Reddit, X) never count as evidence.</summary>
public enum PageRole
{
    Unread = 0,
    /// <summary>The announcement, repository, paper or report the story is about.</summary>
    Original = 1,
    /// <summary>An outlet writing about it.</summary>
    Report = 2,
    Discussion = 3,
}

/// <summary>A page Echo tried to open. Confirms is true only when a quote proving it was found in the page's own text.</summary>
public sealed record SheetPage(int Number, string Url, string Site, string Title, PageRole Role, bool Read, bool Confirms, string Note);

/// <summary>One fact with the source's own words. Verified is set by code (<see cref="Quotes"/>), never by the model.</summary>
public sealed record SheetFact(string Text, string Quote, int Page, string SaidBy, bool SelfReported, bool Verified);

/// <summary>Everything Echo may say about a topic: the pages it read, the facts in them, their limits and any contradictions.</summary>
public sealed record FactSheet(IReadOnlyList<SheetPage> Pages, IReadOnlyList<SheetFact> Facts, IReadOnlyList<string> Limits,
    IReadOnlyList<string> Conflicts, DateTime MadeAt)
{
    public IEnumerable<SheetFact> Verified => Facts.Where(f => f.Verified);
}

/// <summary>Checks that a quote really is in the page, so a made-up or altered quote never counts.</summary>
public static class Quotes
{
    public const int MinWords = 4;

    /// <summary>Lower case, letters and digits only, single spaces. Dots and commas inside numbers stay out of the way.</summary>
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        var space = true;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsLetterOrDigit(c)) { sb.Append(char.ToLowerInvariant(c)); space = false; }
            // "5.6" and "1,200" stay one number, so 5.6 never matches "5 6".
            else if (c is '.' or ',' && i > 0 && i + 1 < text.Length && char.IsDigit(text[i - 1]) && char.IsDigit(text[i + 1]))
            {
                if (c == '.') sb.Append('.');
            }
            else if (c is '\'' or '’') { }
            else if (!space) { sb.Append(' '); space = true; }
        }
        return sb.ToString().Trim();
    }

    /// <summary>True when the quote (at least four words) stands in the page word for word.</summary>
    public static bool Found(string quote, string normalizedPage)
    {
        var q = Normalize(quote);
        if (q.Count(c => c == ' ') + 1 < MinWords) return false;
        return $" {normalizedPage} ".Contains($" {q} ", StringComparison.Ordinal);
    }

    /// <summary>The quote is in the page, and every number the fact states is in that quote.</summary>
    public static bool Proves(string fact, string quote, string normalizedPage) =>
        Found(quote, normalizedPage) && FactNumbers.Unsupported(fact, quote).Count == 0;
}
