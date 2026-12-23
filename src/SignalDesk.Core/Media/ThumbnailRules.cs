using System.Text.RegularExpressions;

namespace SignalDesk.Core.Media;

/// <summary>
/// The words on a Short's thumbnail, in the channel's format: a small label in a yellow pill (company · product), a
/// three-line headline whose middle line is big and yellow, and a teal pill underneath (what the video gives you).
/// </summary>
public sealed record ThumbnailText(string Label, string Top, string Highlight, string Bottom, string Pill);

public static partial class ThumbnailRules
{
    public const int LabelMax = 32;
    public const int LineMax = 22;
    public const int HighlightMax = 16;
    public const int PillMax = 34;

    /// <summary>Trims each part, upper-cases the label, and drops a part that is too long or empty.</summary>
    public static ThumbnailText Clean(ThumbnailText t) => new(
        Fit(t.Label, LabelMax).ToUpperInvariant(), Fit(t.Top, LineMax), Fit(t.Highlight, HighlightMax), Fit(t.Bottom, LineMax), Fit(t.Pill, PillMax));

    /// <summary>
    /// Reasons a thumbnail text can't be used. The facts rule holds here too: every number on the thumbnail must appear in
    /// the title or script it came from, so a thumbnail never claims more than the video.
    /// </summary>
    public static List<string> Problems(ThumbnailText t, string allowed)
    {
        var problems = new List<string>();
        if (t.Highlight.Length == 0) problems.Add("highlight is empty");
        if (t.Top.Length == 0 && t.Bottom.Length == 0) problems.Add("the headline needs a top or bottom line");
        if (t.Label.Length > LabelMax) problems.Add($"label over {LabelMax} characters");
        if (t.Top.Length > LineMax || t.Bottom.Length > LineMax) problems.Add($"a headline line is over {LineMax} characters");
        if (t.Highlight.Length > HighlightMax) problems.Add($"highlight over {HighlightMax} characters");
        if (t.Pill.Length > PillMax) problems.Add($"pill over {PillMax} characters");
        foreach (Match m in Number().Matches($"{t.Label} {t.Top} {t.Highlight} {t.Bottom} {t.Pill}"))
            if (!allowed.Contains(m.Value, StringComparison.OrdinalIgnoreCase)) problems.Add($"the number {m.Value} is not in the title or script");
        return problems;
    }

    /// <summary>
    /// Without Gemini: the first word of the title as the label (usually the company), the rest split into three lines
    /// with the shortest strong chunk in the middle, and a plain pill.
    /// </summary>
    public static ThumbnailText FromTitle(string title, string pill = "What it means for you")
    {
        var words = Regex.Split(title.Trim(), @"\s+").Where(w => w.Length > 0).ToList();
        if (words.Count == 0) return new("AI NEWS", "", "AI NEWS", "", pill);
        var label = words[0].Trim(':', ',', '.');
        var rest = words.Count > 1 ? words.Skip(1).ToList() : words;
        // Middle line: the first chunk with a capital or a digit after the verb ("Claude Sonnet 5.6"), at most 3 words.
        var start = Math.Min(1, rest.Count - 1);
        for (var i = 0; i < rest.Count; i++)
            if (i > 0 && (char.IsUpper(rest[i][0]) || char.IsDigit(rest[i][0]))) { start = i; break; }
        var length = 1;
        while (start + length < rest.Count && length < 3 && Join(rest.Skip(start).Take(length + 1)).Length <= HighlightMax) length++;
        var top = Join(rest.Take(start));
        var highlight = Join(rest.Skip(start).Take(length));
        var bottom = Join(rest.Skip(start + length));
        if (highlight.Length > HighlightMax) highlight = highlight[..HighlightMax].TrimEnd();
        return Clean(new ThumbnailText(label, top, highlight.ToUpperInvariant(), bottom, pill));
    }

    private static string Join(IEnumerable<string> words) => string.Join(' ', words);

    private static string Fit(string? s, int max)
    {
        var t = Regex.Replace(s ?? "", @"\s+", " ").Trim();
        if (t.Length <= max) return t;
        var cut = t[..max];
        var space = cut.LastIndexOf(' ');
        return (space > max / 2 ? cut[..space] : cut).TrimEnd(',', ' ', '·', '-');
    }

    [GeneratedRegex(@"\d+(?:[.,]\d+)?")]
    private static partial Regex Number();
}
