using System.Text.RegularExpressions;

namespace SignalDesk.Core.Content;

/// <summary>What a project's text file (upload_pack.md) says. Null = not found there.</summary>
public sealed record UploadTexts(string? Title, string? Description, List<string>? Tags, string? PinnedComment, string? Caption, string? Playlist = null);

/// <summary>
/// Day 13: reads the text file next to a finished video. The files are written by people and by several video skills, so this looks for the
/// usual labels ("## Description", "**Caption:**", "Tags: …") under a YouTube or an Instagram part, and copies the text as it stands.
/// It never invents anything: what it can't find stays empty on the card.
/// </summary>
public static partial class UploadText
{
    private enum Field { None, Title, Titles, Description, Tags, Comment, Caption, Playlist }

    public static UploadTexts Read(string? text)
    {
        var found = new Dictionary<Field, List<string>>();
        var (field, instagram) = (Field.None, false);
        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) continue;
            if (Label(line) is { } label)
            {
                var name = label.Name.ToLowerInvariant();
                if (label.Heading && (name.Contains("instagram") || name.Contains("reel"))) instagram = true;
                else if (label.Heading && name.Contains("youtube")) instagram = false;
                field = FieldOf(name, instagram);
                // The first text for a field wins, so "Title" isn't replaced by a list of other ideas further down.
                if (field != Field.None && found.ContainsKey(field)) field = Field.None;
                if (field != Field.None) found[field] = label.After.Length > 0 ? [label.After] : [];
                continue;
            }
            if (Rule().IsMatch(line)) { field = Field.None; continue; }
            if (field != Field.None) found[field].Add(Quote().Replace(line, ""));
        }

        string? Text(Field f) => found.TryGetValue(f, out var l) && string.Join('\n', l).Trim() is { Length: > 0 } t ? t : null;
        var title = Text(Field.Title) ?? Text(Field.Titles);
        return new UploadTexts(title is null ? null : FirstTitle(title), Text(Field.Description),
            Text(Field.Tags) is { } tags ? Tags(tags) : null, Text(Field.Comment), Text(Field.Caption),
            Text(Field.Playlist)?.Split('\n')[0].Trim().Trim('*', '`').Trim());
    }

    private static (string Name, string After, bool Heading)? Label(string line)
    {
        if (Heading().Match(line) is { Success: true } h) return (Clean(h.Groups["n"].Value), "", true);
        if (Bold().Match(line) is { Success: true } b && FieldOrStop(b.Groups["n"].Value, Stops())) return (Clean(b.Groups["n"].Value), Clean(b.Groups["r"].Value, keepInner: true), false);
        if (Plain().Match(line) is { Success: true } p && FieldOrStop(p.Groups["n"].Value, PlainStops())) return (Clean(p.Groups["n"].Value), p.Groups["r"].Value.Trim(), false);
        return null;
    }

    /// <summary>A label this reader knows, or one that ends the text before it . "Source:" without marks belongs to the text it stands in.</summary>
    private static bool FieldOrStop(string name, Regex stops)
    {
        var n = Clean(name).ToLowerInvariant();
        return FieldOf(n, false) != Field.None || stops.IsMatch(n);
    }

    private static Field FieldOf(string name, bool instagram)
    {
        var n = Number().Replace(name, "").Trim();
        if (n.Contains("comment")) return Field.Comment;
        if (n.Contains("caption")) return n.Contains("youtube") || n.Contains("subtitle") || n.Contains("closed") ? Field.None : Field.Caption;
        if (n is "playlist" or "youtube playlist") return Field.Playlist;
        if (instagram) return n.StartsWith("description", StringComparison.Ordinal) ? Field.Caption : Field.None;
        if (n.Contains("thumbnail") || n.Contains("cover") || n.Contains("file")) return Field.None;
        if (n.Contains("description")) return Field.Description;
        if (n.Contains("tags") || n.Contains("keywords")) return n.Contains("hash") ? Field.None : Field.Tags;
        if (n.Contains("titles") || n.Contains("title options") || n.Contains("title ideas")) return Field.Titles;
        return n is "title" || TitleName().IsMatch(n) ? Field.Title : Field.None;
    }

    /// <summary>The title marked as chosen in a list, or else the first one, without its number, score, mark or bold.</summary>
    private static string FirstTitle(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var line = Chosen().Replace(lines.FirstOrDefault(l => Chosen().IsMatch(l)) ?? lines.FirstOrDefault() ?? "", "");
        line = Number().Replace(Bullet().Replace(line, ""), "").Replace("**", "").Replace("`", "");
        return Score().Replace(line, "").Trim().Trim('"', '“', '”').Trim();
    }

    private static List<string> Tags(string text) =>
        [.. text.Split([',', '\n']).Select(t => Bullet().Replace(t.Trim(), "").Trim().Trim('`', '*').TrimStart('#').Trim().TrimEnd('.'))
            .Where(t => t.Length is > 0 and <= 60).Distinct(StringComparer.OrdinalIgnoreCase).Take(UploadRules.MaxTags)];

    private static string Clean(string s, bool keepInner = false)
    {
        var t = s.Trim();
        if (!keepInner) t = Brackets().Replace(t, "").Replace("*", "").Replace("`", "");
        return t.Trim().TrimEnd(':').Trim();
    }

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+(?<n>.+)$")] private static partial Regex Heading();
    [GeneratedRegex(@"^\s*(?:[-*]\s+)?\*\*(?<n>[^*]{2,60})\*\*\s*(?:\([^)]*\))?\s*:?\s*(?<r>.*)$")] private static partial Regex Bold();
    [GeneratedRegex(@"^\s*(?<n>[A-Za-z][A-Za-z /&]{2,40}?)(?:\s*\([^)]*\))?\s*:\s*(?<r>.*)$")] private static partial Regex Plain();
    [GeneratedRegex(@"^(settings?|sources?|category|privacy|visibility|playlist|cover|thumbnail|video|files?|hashtags?|notes?|ai use|made for kids|subtitles?|chapters|end screen|checklist)\b")] private static partial Regex Stops();
    [GeneratedRegex(@"^(settings?|category|privacy|visibility|playlist|thumbnail|ai use|made for kids|end screen|checklist)$")] private static partial Regex PlainStops();
    [GeneratedRegex(@"^(youtube |video |chosen |final |shorts? |recommended )*title\b")] private static partial Regex TitleName();
    [GeneratedRegex(@"^\s*(?:-{3,}|\*{3,}|_{3,})\s*$")] private static partial Regex Rule();
    [GeneratedRegex(@"^\s*>\s?")] private static partial Regex Quote();
    [GeneratedRegex(@"^\s*[-*•]\s+")] private static partial Regex Bullet();
    [GeneratedRegex(@"^\s*\d{1,2}[a-z]?[.)]\s*")] private static partial Regex Number();
    [GeneratedRegex(@"\s*(?:(?:←|<-+|✅|✔️?|⭐)\s*\**\(?(?:chosen|picked|final|selected|recommended)?\)?\**|[\[(](?:chosen|picked|selected)[\])])\s*$", RegexOptions.IgnoreCase)] private static partial Regex Chosen();
    [GeneratedRegex(@"\s*\([^)]*\)")] private static partial Regex Brackets();
    [GeneratedRegex(@"\s*(?:[—–|-]\s*|\()(?:score\s*:?\s*)?\d{1,3}(?:\s*/\s*100)?\)?\s*$", RegexOptions.IgnoreCase)] private static partial Regex Score();
}
