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
public sealed record SheetPage(int Number, string Url, string Site, string Title, PageRole Role, bool Read, bool Confirms, string Note)
{
    /// <summary>For a page on GitHub: the project's age and use, when GitHub gave them.</summary>
    public RepositoryFacts? Repository { get; init; }
    /// <summary>When the page says it was published (UTC).</summary>
    public DateTime? Published { get; init; }
    /// <summary>The site that this report only repeats, copied or reworded (<see cref="CopiedText"/>): it confirms nothing by itself.</summary>
    public string? CopyOf { get; init; }
}

/// <summary>One fact with the source's own words. Verified is set by code (<see cref="Quotes"/>), never by the model.</summary>
public sealed record SheetFact(string Text, string Quote, int Page, string SaidBy, bool SelfReported, bool Verified);

/// <summary>Everything Echo may say about a topic: the pages it read, the facts in them, their limits and any contradictions.</summary>
public sealed record FactSheet(IReadOnlyList<SheetPage> Pages, IReadOnlyList<SheetFact> Facts, IReadOnlyList<string> Limits,
    IReadOnlyList<string> Conflicts, DateTime MadeAt)
{
    /// <summary>What the sources say really happened, in one sentence and proven by a quote (also the first fact). Null on older sheets, or when no quote proved it.</summary>
    public string? MainPoint { get; init; }
    public IEnumerable<SheetFact> Verified => Facts.Where(f => f.Verified);
}

/// <summary>Checks that a quote really is in the page, so a made-up or altered quote never counts.</summary>
public static class Quotes
{
    public const int MinWords = 4;
    private static readonly System.Text.RegularExpressions.Regex Address = new(@"https?://\S+", System.Text.RegularExpressions.RegexOptions.IgnoreCase
        | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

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
        // A web address or a badge is not a statement: the words are counted without them.
        if (Normalize(Address.Replace(quote, " ")).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < MinWords) return false;
        var q = Normalize(quote);
        return $" {normalizedPage} ".Contains($" {q} ", StringComparison.Ordinal);
    }

    /// <summary>The quote is in the page, and every number the fact states is in that quote.</summary>
    public static bool Proves(string fact, string quote, string normalizedPage) =>
        Found(quote, normalizedPage) && FactNumbers.Unsupported(fact, quote).Count == 0;

    /// <summary>Share of a fact's key words that its quote must have.</summary>
    public const double MinCover = 0.7;

    /// <summary>
    /// True when the fact stays inside its quote: at least 70% of its key words are there too (word endings don't matter).
    /// It catches a true quote put under a sentence that claims more, such as "in public beta" when the quote never says beta.
    /// </summary>
    public static bool Covers(string fact, string quote)
    {
        if (DropsDoubt(fact, quote)) return false;
        static IEnumerable<string> Stems(string s) => Normalize(s).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 2 && !Filler.Contains(w)).Select(w => w.Length > 5 ? w[..5] : w.Length > 3 ? w.TrimEnd('s') : w).Distinct();
        var said = Stems(quote).ToHashSet(StringComparer.Ordinal);
        var fc = Stems(fact).ToList();
        return fc.Count == 0 || fc.Count(said.Contains) >= MinCover * fc.Count;
    }

    private const string Unsure = @"reportedly|allegedly|alleged|supposedly|apparently|purported(ly)?|rumou?r(s|ed)?|unconfirmed|suspected|might|could|may(?!\s+\d)";
    private static readonly System.Text.RegularExpressions.Regex Doubt = new($@"\b({Unsure})\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase
        | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly System.Text.RegularExpressions.Regex StillDoubt = new($@"\b({Unsure}|said to be|reports? (say|that)|according to|possib(le|ly))\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// The source is not sure and the fact sounds sure. 31 Dec 2026: "The FBI is reportedly investigating" became "The FBI is investigating".
    /// </summary>
    public static bool DropsDoubt(string fact, string quote) => Doubt.IsMatch(quote) && !StillDoubt.IsMatch(fact);

    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "that", "this", "these", "those", "their", "its", "are", "was", "were", "has", "have", "had", "been", "being",
        "says", "said", "can", "will", "from", "into", "which", "who", "they", "them", "you", "your", "also", "when", "while", "than", "then",
        "there", "it", "one", "other", "more", "through", "using", "use", "uses", "include", "includes", "including",
    };

    private static readonly System.Text.RegularExpressions.Regex Measured = new(
        @"\d\s*(%|percent|x\b|×|times\b|[kmg]i?b\b|ms\b|s\b|sec|min|hour|day|token|tok\b|point|fps\b|param)|benchmark|accura|faster|slower|cheaper|outperform|scor(e|ed|es)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The quote gives a result somebody measured, not just a name, a version or an address.</summary>
    public static bool IsMeasured(string quote) => Measured.IsMatch(quote);
}
