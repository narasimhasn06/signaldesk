using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SignalDesk.Core.Media;

/// <summary>A word as it is shown in the captions, with when it is spoken (seconds from the start of its part).</summary>
public sealed record CaptionWord(string Text, double Start, double End);

/// <summary>Captions are shown a few words at a time; the word being spoken is highlighted.</summary>
public sealed record CaptionChunk(IReadOnlyList<CaptionWord> Words);

/// <summary>One body beat: its paragraph, when it starts and ends in the body audio, and its headline.</summary>
public sealed record Beat(int Number, string Text, double Start, double End, string Headline, string? KeyNumber);

/// <summary>Pure rules of the Day 7 composer (captions, beats, card text), easy to test.</summary>
public static partial class ComposeRules
{
    public const int CaptionMaxWords = 4;
    public const int CaptionMaxChars = 24;
    /// <summary>Card headlines: tried from the largest size down until the headline fits in three lines.</summary>
    public static readonly int[] HeadlineSizes = [104, 92, 80, 72, 64];
    /// <summary>Usable text width on a 1080 px card (80 px margins).</summary>
    public const int TextWidth = 920;
    /// <summary>Average glyph width of Noto Sans Bold as a share of the font size (a little generous, so lines never overflow).</summary>
    public const double GlyphWidth = 0.58;

    /// <summary>
    /// Words and their times from an ElevenLabs alignment ({ characters, character_start_times_seconds,
    /// character_end_times_seconds }). Whitespace separates words.
    /// </summary>
    public static List<CaptionWord> SpokenWords(string alignmentJson)
    {
        var words = new List<CaptionWord>();
        if (string.IsNullOrWhiteSpace(alignmentJson)) return words;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(alignmentJson); }
        catch (JsonException) { return words; }
        using (doc)
        {
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object
                || !r.TryGetProperty("characters", out var chars) || chars.ValueKind != JsonValueKind.Array
                || !r.TryGetProperty("character_start_times_seconds", out var starts) || starts.ValueKind != JsonValueKind.Array
                || !r.TryGetProperty("character_end_times_seconds", out var ends) || ends.ValueKind != JsonValueKind.Array)
                return words;
            var n = Math.Min(chars.GetArrayLength(), Math.Min(starts.GetArrayLength(), ends.GetArrayLength()));
            var sb = new StringBuilder();
            double start = 0, end = 0;
            for (var i = 0; i < n; i++)
            {
                var c = chars[i].GetString() ?? "";
                if (c.Length == 0 || char.IsWhiteSpace(c[0]))
                {
                    if (sb.Length > 0) { words.Add(new CaptionWord(sb.ToString(), start, end)); sb.Clear(); }
                    continue;
                }
                if (sb.Length == 0) start = starts[i].GetDouble();
                sb.Append(c);
                end = ends[i].GetDouble();
            }
            if (sb.Length > 0) words.Add(new CaptionWord(sb.ToString(), start, end));
        }
        return words;
    }

    /// <summary>
    /// The words as written (the script, before pronunciation rewrites) timed by the spoken words. A written word that
    /// was spoken as several ("LLMs" → "L L Ms") takes their whole span. When the counts don't line up, the written
    /// words share the spoken time in proportion to their length.
    /// </summary>
    public static List<CaptionWord> TimeWords(string displayText, IReadOnlyList<CaptionWord> spoken, IReadOnlyList<Pronunciation> rules,
        double duration)
    {
        var display = WordsOf(displayText);
        if (display.Count == 0) return [];
        var counts = display.Select(w => Math.Max(1, WordsOf(MediaRules.Pronounce(w, rules)).Count)).ToList();
        if (counts.Sum() == spoken.Count)
        {
            var result = new List<CaptionWord>();
            var k = 0;
            for (var i = 0; i < display.Count; i++)
            {
                var first = spoken[k];
                var last = spoken[k + counts[i] - 1];
                result.Add(new CaptionWord(display[i], first.Start, last.End));
                k += counts[i];
            }
            return result;
        }

        // Fallback: spread the words over the spoken span (or the whole part) by length.
        var from = spoken.Count > 0 ? spoken[0].Start : 0;
        var to = spoken.Count > 0 ? spoken[^1].End : duration;
        if (to <= from) to = from + Math.Max(0.5, duration);
        var total = display.Sum(w => w.Length + 1.0);
        var t = from;
        var list = new List<CaptionWord>();
        foreach (var w in display)
        {
            var len = (to - from) * (w.Length + 1.0) / total;
            list.Add(new CaptionWord(w, Math.Round(t, 3), Math.Round(t + len, 3)));
            t += len;
        }
        return list;
    }

    public static List<string> WordsOf(string text) =>
        (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Groups words into caption chunks: at most 4 words or 24 characters, and a sentence end closes a chunk.</summary>
    public static List<CaptionChunk> Chunks(IReadOnlyList<CaptionWord> words)
    {
        var chunks = new List<CaptionChunk>();
        var current = new List<CaptionWord>();
        var chars = 0;
        foreach (var w in words)
        {
            if (current.Count > 0 && (current.Count >= CaptionMaxWords || chars + 1 + w.Text.Length > CaptionMaxChars))
            {
                chunks.Add(new CaptionChunk(current));
                current = [];
                chars = 0;
            }
            current.Add(w);
            chars += (chars == 0 ? 0 : 1) + w.Text.Length;
            if (EndsSentence(w.Text)) { chunks.Add(new CaptionChunk(current)); current = []; chars = 0; }
        }
        if (current.Count > 0) chunks.Add(new CaptionChunk(current));
        return chunks;
    }

    private static bool EndsSentence(string word) => word.Length > 0 && word[^1] is '.' or '!' or '?' or '।' or ':' or ';';

    /// <summary>
    /// The .ass subtitle file: one event per word, showing its chunk with that word in the accent colour.
    /// Times are absolute (the parts' offsets already added).
    /// </summary>
    public static string Ass(IReadOnlyList<CaptionChunk> chunks, string fontName, string accentHex, int fontSize = 76, int marginV = 360)
    {
        var accent = AssColour(accentHex);
        var sb = new StringBuilder();
        sb.Append("[Script Info]\nScriptType: v4.00+\nPlayResX: 1080\nPlayResY: 1920\nWrapStyle: 0\nScaledBorderAndShadow: yes\n\n");
        sb.Append("[V4+ Styles]\n");
        sb.Append("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"Style: Cap,{fontName},{fontSize},&H00FFFFFF,&H00FFFFFF,&H00000000,&H64000000,-1,0,0,0,100,100,0,0,1,6,0,2,80,80,{marginV},1\n\n");
        sb.Append("[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");
        for (var c = 0; c < chunks.Count; c++)
        {
            var words = chunks[c].Words;
            var chunkEnd = words[^1].End + 0.15;
            if (c + 1 < chunks.Count) chunkEnd = Math.Min(chunkEnd, chunks[c + 1].Words[0].Start);
            for (var i = 0; i < words.Count; i++)
            {
                var start = words[i].Start;
                var end = i + 1 < words.Count ? words[i + 1].Start : chunkEnd;
                if (end <= start) end = start + 0.05;
                var text = string.Join(" ", words.Select((w, j) => j == i ? $"{{\\c{accent}}}{AssText(w.Text)}{{\\c&HFFFFFF&}}" : AssText(w.Text)));
                sb.Append(CultureInfo.InvariantCulture, $"Dialogue: 0,{AssTime(start)},{AssTime(end)},Cap,,0,0,0,,{text}\n");
            }
        }
        return sb.ToString();
    }

    /// <summary>h:mm:ss.cc, as .ass wants it.</summary>
    public static string AssTime(double seconds)
    {
        var cs = (long)Math.Round(Math.Max(0, seconds) * 100, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{cs / 360000}:{cs / 6000 % 60:00}:{cs / 100 % 60:00}.{cs % 100:00}");
    }

    /// <summary>"#0F766E" → "&amp;H6E760F&amp;" (ASS colours are blue, green, red).</summary>
    public static string AssColour(string hex)
    {
        var h = NormaliseHex(hex) ?? "#2DD4BF";
        return $"&H{h[5..7]}{h[3..5]}{h[1..3]}&";
    }

    /// <summary>"#0f766e" or "0F766E" → "#0F766E"; null when it isn't a colour.</summary>
    public static string? NormaliseHex(string? hex)
    {
        var h = (hex ?? "").Trim().TrimStart('#');
        return h.Length == 6 && h.All(char.IsAsciiHexDigit) ? "#" + h.ToUpperInvariant() : null;
    }

    private static string AssText(string s) => s.Replace("\\", "/").Replace("{", "(").Replace("}", ")");

    /// <summary>
    /// The body's beats: its paragraphs, each timed from its first word to the next beat's first word, with the
    /// on-screen headline for that beat (the script's lines in order; with more lines than beats, the ones that fit the spoken words best;
    /// a beat without one gets its first words).
    /// </summary>
    public static List<Beat> Beats(string bodyText, IReadOnlyList<CaptionWord> bodyWords, IReadOnlyList<string> headlines, double bodyDuration)
    {
        var paragraphs = Regex.Split((bodyText ?? "").Replace("\r\n", "\n").Trim(), @"\n\s*\n")
            .Select(p => Regex.Replace(p, @"\s+", " ").Trim()).Where(p => p.Length > 0).ToList();
        if (paragraphs.Count == 0) return [];
        var lines = headlines.Select(h => (h ?? "").Trim()).Where(h => h.Length > 0).ToList();
        if (lines.Count > paragraphs.Count) lines = BestLines(lines, paragraphs);
        var beats = new List<Beat>();
        var wordIndex = 0;
        var starts = new List<double>();
        foreach (var p in paragraphs)
        {
            starts.Add(wordIndex < bodyWords.Count ? (wordIndex == 0 ? 0 : bodyWords[wordIndex].Start) : bodyDuration);
            wordIndex += WordsOf(p).Count;
        }
        for (var i = 0; i < paragraphs.Count; i++)
        {
            var end = i + 1 < paragraphs.Count ? starts[i + 1] : bodyDuration;
            var headline = i < lines.Count ? lines[i] : FirstWords(paragraphs[i], 7);
            beats.Add(new Beat(i + 1, paragraphs[i], Math.Round(starts[i], 3), Math.Round(Math.Max(end, starts[i] + 0.5), 3), headline, KeyNumber(paragraphs[i])));
        }
        return beats;
    }

    /// <summary>
    /// As many lines as there are beats, still in order, sharing the most words with what is said. 30 Dec 2026: four headlines for three beats,
    /// the first one about the hook, so every card was one beat behind the voice. On a tie the earlier lines stay.
    /// </summary>
    private static List<string> BestLines(List<string> lines, List<string> paragraphs)
    {
        static HashSet<string> Stems(string s) => [.. Trust.Quotes.Normalize(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2).Select(w => w.Length > 5 ? w[..5] : w)];
        var said = paragraphs.Select(Stems).ToList();
        double Fit(int line, int beat) => Stems(lines[line]) is { Count: > 0 } s ? (double)s.Count(said[beat].Contains) / s.Count : 0;
        // best[l] = the best choice for the beats so far that ends with line l.
        var best = Enumerable.Range(0, lines.Count).Select(l => (Score: Fit(l, 0), Chosen: new List<int> { l })).ToList();
        for (var b = 1; b < paragraphs.Count; b++)
            best = Enumerable.Range(0, lines.Count).Select(l =>
            {
                var before = best.Take(l).Where(x => x.Chosen.Count == b).OrderByDescending(x => x.Score).FirstOrDefault();
                return before.Chosen is null ? (Score: 0d, Chosen: new List<int>()) : (Score: before.Score + Fit(l, b), Chosen: [.. before.Chosen, l]);
            }).ToList();
        return [.. best.Where(x => x.Chosen.Count == paragraphs.Count).OrderByDescending(x => x.Score).First().Chosen.Select(i => lines[i])];
    }

    public static string FirstWords(string text, int n)
    {
        var words = WordsOf(text);
        var s = string.Join(" ", words.Take(n)).TrimEnd(',', ';', ':');
        return words.Count > n ? s + "…" : s;
    }

    /// <summary>The first figure in a beat that says something on its own ("2x", "$20", "40%", "1.5M", "23 GiB"), or null.
    /// A number without a sign or a unit ("23", a version like "4.1") is never shown big.</summary>
    public static string? KeyNumber(string text)
    {
        foreach (Match m in KeyNumberRegex().Matches(text ?? ""))
        {
            var number = m.Groups["n"].Value.TrimEnd('.', ',');
            if (number.Length > 7) continue;
            if (!char.IsAsciiDigit(number[0]) || !char.IsAsciiDigit(number[^1])) return number;
            if (m.Groups["unit"] is { Success: true } unit) return $"{number} {unit.Value}";
        }
        return null;
    }

    /// <summary>Word wrap to at most <paramref name="maxChars"/> characters per line (a longer word gets a line of its own).</summary>
    public static List<string> Wrap(string text, int maxChars)
    {
        var lines = new List<string>();
        var line = new StringBuilder();
        foreach (var w in WordsOf(text))
        {
            if (line.Length > 0 && line.Length + 1 + w.Length > maxChars) { lines.Add(line.ToString()); line.Clear(); }
            if (line.Length > 0) line.Append(' ');
            line.Append(w);
        }
        if (line.Length > 0) lines.Add(line.ToString());
        return lines;
    }

    /// <summary>The largest headline size whose wrapped lines fit in <paramref name="maxLines"/> lines.</summary>
    public static (int Size, List<string> Lines) FitHeadline(string text, int maxLines = 3, IReadOnlyList<int>? sizes = null)
    {
        sizes ??= HeadlineSizes;
        foreach (var size in sizes)
        {
            var lines = Wrap(text, CharsPerLine(size));
            if (lines.Count <= maxLines) return (size, lines);
        }
        var smallest = sizes[^1];
        var all = Wrap(text, CharsPerLine(smallest));
        if (all.Count > maxLines) { all = all.Take(maxLines).ToList(); all[^1] = all[^1].TrimEnd('.', ',') + "…"; }
        return (smallest, all);
    }

    public static int CharsPerLine(int fontSize) => Math.Max(8, (int)(TextWidth / (fontSize * GlyphWidth)));

    [GeneratedRegex(@"(?<![\p{L}\d.,])(?<n>[$€₹£]?\d[\d,]*(?:\.\d+)?(?:%|x\b|×|[KMB]\b|k\b|(?=(?:[KMGT]i?B|ms|fps)\b)|(?![\p{L}\d]|[.,]\d)))(?:[ \u00a0-]?(?<unit>[KMGT]i?B|ms|fps|tok/s|tokens?|parameters?|seconds?|minutes?|hours?|days?|weeks?|months?|years?|times|languages?|countries|developers|users)\b(?!/))?")]
    private static partial Regex KeyNumberRegex();
}
