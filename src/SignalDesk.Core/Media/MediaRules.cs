using System.Text.RegularExpressions;

namespace SignalDesk.Core.Media;

/// <summary>The three spoken parts of a Short: the hook and the close are on camera, the body is voice over visuals.</summary>
public sealed record ScriptParts(string Hook, string Body, string Close)
{
    public IEnumerable<(string Name, string Text)> All()
    {
        yield return ("hook", Hook);
        if (Body.Length > 0) yield return ("body", Body);
        yield return ("close", Close);
    }
}

/// <summary>Where the two face clips are cut from one base clip (seconds).</summary>
public sealed record ClipCut(double HookStart, double HookLength, double CloseStart, double CloseLength);

/// <summary>One "word=how to say it" rule.</summary>
public sealed record Pronunciation(string Word, string SayAs);

/// <summary>Pure rules of the avatar studio, easy to test.</summary>
public static partial class MediaRules
{
    /// <summary>Lip sync needs the video at least as long as the audio; a little extra keeps the last word clean.</summary>
    public const double FacePadding = 0.4;
    /// <summary>Skip the first seconds of a base clip (the presenter settling in).</summary>
    public const double ClipLeadIn = 3.0;
    public const int MaxPronunciations = 40;

    public static readonly IReadOnlyList<string> DefaultPronunciations =
    [
        "LLM=L L M", "LLMs=L L Ms", "n8n=n eight n", ".NET=dot net", "API=A P I", "APIs=A P Is", "GPT=G P T", "SDK=S D K",
    ];

    /// <summary>
    /// The script as Echo writes it: hook, blank line, beats, blank line, call to action. With blank lines the first
    /// paragraph is the hook and the last the close; without them the first and last sentences are used.
    /// </summary>
    public static ScriptParts Split(string script)
    {
        var text = (script ?? "").Replace("\r\n", "\n").Trim();
        var paragraphs = ParagraphSplit().Split(text).Select(p => Squash(p)).Where(p => p.Length > 0).ToList();
        if (paragraphs.Count >= 2)
            return new ScriptParts(paragraphs[0], string.Join("\n\n", paragraphs.Skip(1).Take(paragraphs.Count - 2)), paragraphs[^1]);

        var sentences = SentenceSplit().Split(text).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        return sentences.Count switch
        {
            0 => new ScriptParts("", "", ""),
            1 => new ScriptParts(sentences[0], "", ""),
            2 => new ScriptParts(sentences[0], "", sentences[1]),
            _ => new ScriptParts(sentences[0], string.Join(" ", sentences.Skip(1).Take(sentences.Count - 2)), sentences[^1]),
        };
    }

    /// <summary>Reads "word=say as" lines; blank and malformed lines are skipped.</summary>
    public static List<Pronunciation> ParsePronunciations(IEnumerable<string> lines) => lines
        .Select(l => (l ?? "").Split('=', 2))
        .Where(p => p.Length == 2 && p[0].Trim().Length > 0 && p[1].Trim().Length > 0)
        .Select(p => new Pronunciation(p[0].Trim(), p[1].Trim()))
        .GroupBy(p => p.Word, StringComparer.Ordinal).Select(g => g.Last())
        .ToList();

    /// <summary>Problems with a pronunciation list (empty when it can be saved).</summary>
    public static List<string> ValidatePronunciations(IReadOnlyList<string> lines)
    {
        var problems = new List<string>();
        if (lines.Count > MaxPronunciations) problems.Add($"Use at most {MaxPronunciations} pronunciations.");
        foreach (var l in lines)
        {
            var parts = l.Split('=', 2);
            if (parts.Length != 2 || parts[0].Trim().Length == 0 || parts[1].Trim().Length == 0)
                problems.Add($"\"{l}\" should look like WORD=how to say it.");
            else if (parts[0].Trim().Length > 40 || parts[1].Trim().Length > 60)
                problems.Add($"\"{l}\" is too long (40 characters for the word, 60 for how to say it).");
        }
        return problems;
    }

    /// <summary>Replaces whole words (case-sensitive), longest rule first, so "LLMs" wins over "LLM".</summary>
    public static string Pronounce(string text, IReadOnlyList<Pronunciation> rules)
    {
        foreach (var r in rules.OrderByDescending(r => r.Word.Length))
            text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(r.Word)}(?![\p{{L}}\p{{N}}])", r.SayAs.Replace("$", "$$", StringComparison.Ordinal));
        return text;
    }

    /// <summary>Wait before poll number <paramref name="attempt"/> (0-based): 5 s, then ×1.5 each time, at most 30 s.</summary>
    public static TimeSpan PollDelay(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(30, 5 * Math.Pow(1.5, Math.Max(0, attempt))));

    /// <summary>How many polls fit in <paramref name="limit"/> with that back-off.</summary>
    public static int PollsWithin(TimeSpan limit)
    {
        var total = TimeSpan.Zero;
        var n = 0;
        while (total + PollDelay(n) <= limit) total += PollDelay(n++);
        return n;
    }

    public static long TtsCredits(int characters, double creditsPerCharacter) => (long)Math.Ceiling(characters * creditsPerCharacter);

    /// <summary>Eleven Lipsync bills the video's length, not the audio's.</summary>
    public static long LipsyncCredits(double videoSeconds, double creditsPerSecond) => (long)Math.Ceiling(videoSeconds * creditsPerSecond);

    /// <summary>
    /// Credits per second of lip sync from earlier renders: what the account was charged, less the voice, over the seconds sent.
    /// A result under the configured rate, or over four times it (something else ran on the account), is brought back to that range.
    /// </summary>
    public static double MeasuredRate(IEnumerable<(long Measured, long VoiceCredits, double Seconds)> renders, double configured)
    {
        var rates = renders.Where(r => r.Seconds > 0.5 && r.Measured > r.VoiceCredits).Select(r => (r.Measured - r.VoiceCredits) / r.Seconds)
            .Select(r => Math.Clamp(r, configured, configured * 4)).ToList();
        return rates.Count == 0 ? configured : Math.Round(rates.Average(), 1);
    }

    public static decimal Usd(long credits, decimal usdPerCredit) => Math.Round(credits * usdPerCredit, 4);

    /// <summary>The same pack always gets the same base clip; different packs spread over the list.</summary>
    public static string? PickClip(IReadOnlyList<string> clips, Guid packId)
    {
        if (clips.Count == 0) return null;
        var sum = packId.ToByteArray().Aggregate(0, (a, b) => a + b);
        return clips[sum % clips.Count];
    }

    /// <summary>
    /// Cuts for the hook and the close from one base clip: the hook after the lead-in, the close from the second half,
    /// never overlapping. Null when the clip is too short for both.
    /// </summary>
    public static ClipCut? Cut(double clipSeconds, double hookAudio, double closeAudio)
    {
        var hook = hookAudio + FacePadding;
        var close = closeAudio > 0 ? closeAudio + FacePadding : 0;
        var hookStart = Math.Min(ClipLeadIn, Math.Max(0, clipSeconds - hook - close - 1));
        var hookEnd = hookStart + hook;
        var closeStart = Math.Max(hookEnd + 1, Math.Round(clipSeconds / 2, 1));
        if (closeStart + close > clipSeconds - 0.2) closeStart = hookEnd + 0.5;
        if (closeStart + close > clipSeconds - 0.2 || hookEnd > clipSeconds) return null;
        return new ClipCut(Math.Round(hookStart, 2), Math.Round(hook, 2), Math.Round(closeStart, 2), Math.Round(close, 2));
    }

    private static string Squash(string s) => SpaceRun().Replace(s.Replace('\n', ' '), " ").Trim();

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex ParagraphSplit();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceSplit();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex SpaceRun();
}
