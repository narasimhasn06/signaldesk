using System.Text;

namespace SignalDesk.Core.Radar;

/// <summary>
/// Near-duplicate titles: the same story syndicated with different punctuation, case or a word or two changed.
/// Titles are reduced to their key words and compared with the Jaccard index (shared words / all words).
/// </summary>
public static class TitleSimilarity
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "of", "to", "in", "for", "and", "or", "on", "with", "is", "are", "was", "be", "its", "it",
        "at", "by", "from", "as", "this", "that", "how", "why", "what", "now", "new", "just", "into", "your", "you",
        "s", "via", "says", "say", "about", "after", "over", "will", "can", "has", "have",
    };

    /// <summary>Lower-case key words in first-seen order, joined by spaces: "openai releases gpt 6 3 astra".</summary>
    public static string Normalize(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var sb = new StringBuilder(title.Length);
        foreach (var c in title.Normalize(NormalizationForm.FormKC))
            sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var words = sb.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !StopWords.Contains(w) && seen.Add(w));
        return string.Join(' ', words);
    }

    /// <summary>0 (nothing shared) to 1 (same key words). Both arguments are Normalize() results.</summary>
    public static double Jaccard(string keyA, string keyB)
    {
        var a = Words(keyA);
        var b = Words(keyB);
        if (a.Count == 0 || b.Count == 0) return 0;
        var shared = a.Count(b.Contains);
        return (double)shared / (a.Count + b.Count - shared);
    }

    /// <summary>The headline that a repeated headline belongs to: at least 60% of its key words, and the best of the list. Null when none fits.</summary>
    public static int? BestMatch(string? repeated, IEnumerable<(int Index, string Title)> titles)
    {
        var said = Words(Normalize(repeated));
        if (said.Count == 0) return null;
        int? best = null;
        var top = (Share: 0.0, Same: 0.0);
        foreach (var (index, title) in titles)
        {
            var words = Words(Normalize(title));
            if (words.Count == 0) continue;
            // The answer may repeat the summary too, so extra words don't count against it; they only decide a tie.
            var shared = words.Count(said.Contains);
            var score = (Share: (double)shared / words.Count, Same: (double)shared / (words.Count + said.Count - shared));
            if (score.Share >= 0.6 && score.CompareTo(top) > 0) (best, top) = (index, score);
        }
        return best;
    }

    /// <summary>
    /// True when two normalized titles describe the same story. Very short titles (fewer than 3 key words)
    /// only match when they are identical, so "OpenAI news" never swallows another story.
    /// </summary>
    public static bool AreNearDuplicates(string keyA, string keyB, double threshold)
    {
        if (keyA.Length == 0 || keyB.Length == 0) return false;
        if (keyA == keyB) return true;
        if (Words(keyA).Count < 3 || Words(keyB).Count < 3) return false;
        return Jaccard(keyA, keyB) >= threshold;
    }

    private static HashSet<string> Words(string key) =>
        new(key.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
}
