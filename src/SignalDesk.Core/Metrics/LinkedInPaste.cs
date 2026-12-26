using System.Globalization;
using System.Text.RegularExpressions;

namespace SignalDesk.Core.Metrics;

public sealed record PastedNumbers(long? Views, long? Likes, long? Comments, long? Shares)
{
    public bool Empty => Views is null && Likes is null && Comments is null && Shares is null;
}

/// <summary>
/// Day 12: finds the four numbers in the text of LinkedIn's "Post analytics" page, copied by the owner with Ctrl+A, Ctrl+C. The page puts
/// the number before its label ("306 Impressions") or after it ("Reactions 2"), on one line or two. What isn't found stays empty.
/// </summary>
public static partial class LinkedInPaste
{
    public const int MaxLength = 200_000;

    public static PastedNumbers Read(string? text)
    {
        var lines = (text ?? "").Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l.Length > 0).ToList();
        // The page's own part starts at "Discovery"; before it are the menu and the post's text.
        var start = lines.FindIndex(l => l.Equals("Discovery", StringComparison.OrdinalIgnoreCase));
        if (start >= 0) lines = lines[start..];
        var engagement = lines.FindIndex(l => l.Equals("Engagement", StringComparison.OrdinalIgnoreCase));
        var rest = engagement >= 0 ? lines[engagement..] : lines;
        // The number stands on the same side of every label, so a missing one is never filled with its neighbour's.
        var reactions = rest.FindIndex(l => l.Equals("Reactions", StringComparison.OrdinalIgnoreCase));
        var first = reactions > 0 && Number(rest[reactions - 1]) is not null;
        var discovery = lines.FindIndex(l => l.Equals("Impressions", StringComparison.OrdinalIgnoreCase));
        return new(Find(lines, discovery > 0 && Number(lines[discovery - 1]) is not null, "Impressions", "Impression"), Find(rest, first, "Reactions", "Reaction"), Find(rest, first, "Comments", "Comment"), Find(rest, first, "Reposts", "Repost"));
    }

    private static long? Find(List<string> lines, bool numberFirst, params string[] labels)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            foreach (var label in labels)
            {
                if (lines[i].StartsWith(label + " ", StringComparison.OrdinalIgnoreCase) && Number(lines[i][(label.Length + 1)..]) is { } after) return after;
                if (lines[i].EndsWith(" " + label, StringComparison.OrdinalIgnoreCase) && Number(lines[i][..^(label.Length + 1)]) is { } before) return before;
            }
            if (!labels.Any(l => lines[i].Equals(l, StringComparison.OrdinalIgnoreCase))) continue;
            var at = numberFirst ? i - 1 : i + 1;
            if (at >= 0 && at < lines.Count && Number(lines[at]) is { } n) return n;
        }
        return null;
    }

    /// <summary>"1,234", "12.5K" or "3M"; never a percentage or a time ("3d").</summary>
    public static long? Number(string s)
    {
        var m = Count().Match(s.Trim());
        if (!m.Success) return null;
        var factor = m.Groups[2].Value.ToUpperInvariant() switch { "K" => 1_000m, "M" => 1_000_000m, _ => 1m };
        return decimal.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n * factor < 1_000_000_000
            && (factor > 1 || n == Math.Truncate(n)) ? (long)(n * factor) : null;
    }

    [GeneratedRegex(@"^(\d{1,3}(?:,\d{2,3})+|\d+(?:\.\d+)?)\s?([KkMm]?)$")]
    private static partial Regex Count();
    [GeneratedRegex(@"[\s\u00a0\u200b-\u200f]+")]
    private static partial Regex Spaces();
}
