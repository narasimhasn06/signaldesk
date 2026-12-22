using System.Globalization;
using System.Text.RegularExpressions;

namespace SignalDesk.Core.Content;

/// <summary>A sentence whose numbers don't appear in any source.</summary>
public sealed record NumberProblem(string Sentence, IReadOnlyList<string> Missing);

/// <summary>
/// The check that runs with or without Gemini: every number a draft states (a percentage, a price, a version, a count
/// above ten) must appear somewhere in the topic's sources. It catches the commonest invented claim, a made-up figure.
/// Small counts ("3 things"), years and durations ("60 seconds") are left out, so a hook or call to action isn't flagged.
/// </summary>
public static partial class FactNumbers
{
    /// <summary>The numbers a draft states, as plain digits ("1,200" → "1200", "$40" → "40", "5.6" → "5.6").</summary>
    public static IReadOnlyList<string> Claimed(string text) => Find(text, forClaims: true);

    /// <summary>Sentences whose numbers are missing from <paramref name="sourceText"/>.</summary>
    public static IReadOnlyList<NumberProblem> Unsupported(string draft, string sourceText)
    {
        var known = Find(sourceText, forClaims: false).ToHashSet(StringComparer.Ordinal);
        var problems = new List<NumberProblem>();
        foreach (var sentence in Sentences(draft))
        {
            var missing = Claimed(sentence).Where(n => !known.Contains(n)).Distinct().ToList();
            if (missing.Count > 0) problems.Add(new NumberProblem(sentence, missing));
        }
        return problems;
    }

    public static IEnumerable<string> Sentences(string text) =>
        SentenceSplit().Split(UrlRegex().Replace(text, " "))
            .Select(s => s.Trim())
            .Where(s => s.Length > 0 && !s.StartsWith("Sources:", StringComparison.OrdinalIgnoreCase));

    private static List<string> Find(string text, bool forClaims)
    {
        var clean = HashtagRegex().Replace(UrlRegex().Replace(text ?? "", " "), " ");
        var result = new List<string>();
        foreach (Match m in NumberRegex().Matches(clean))
        {
            var digits = m.Groups["n"].Value.Replace(",", "", StringComparison.Ordinal);
            if (digits.EndsWith('.')) digits = digits.TrimEnd('.');
            if (digits.Length == 0) continue;
            var unit = m.Groups["u"].Value.Trim().ToLowerInvariant();
            if (forClaims)
            {
                var hasUnit = unit.Length > 0 || m.Value.StartsWith('$') || m.Value.StartsWith('₹');
                var isInteger = !digits.Contains('.');
                if (isInteger && !hasUnit && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var v))
                {
                    if (v <= 10) continue;                                    // "3 things", "top 5"
                    if (digits.Length == 4 && v is >= 1900 and <= 2099) continue;   // years
                }
                var after = clean[(m.Index + m.Length)..].TrimStart(' ', '-');
                if (DurationAfter().IsMatch(after) && !hasUnit) continue;     // "60 seconds", "in 45 sec"
            }
            result.Add(digits);
        }
        return result;
    }

    [GeneratedRegex(@"(?<![\p{L}\p{N}.])[$₹]?(?<n>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)(?<u>\s?(?:%|percent\b|x\b|k\b|m\b|bn\b|million\b|billion\b|crore\b|lakh\b))?", RegexOptions.IgnoreCase)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"^(?:sec|secs|second|seconds|min|mins|minute|minutes)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DurationAfter();

    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"(?<![\w#])#\w+")]
    private static partial Regex HashtagRegex();

    [GeneratedRegex(@"(?<=[.!?])\s+|\n+")]
    private static partial Regex SentenceSplit();
}
