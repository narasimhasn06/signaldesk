using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SignalDesk.Core.Domain;

namespace SignalDesk.Core.Content;

/// <summary>What the writer returns before Echo adds links and hashtags (one Gemini call, JSON).</summary>
public sealed record WrittenPack(
    string LinkedInText, IReadOnlyList<string> LinkedInHashtags,
    string ScriptHook, IReadOnlyList<string> ScriptBeats, string ScriptCta, IReadOnlyList<string> ScriptHeadlines,
    string YouTubeTitle, string YouTubeDescription, IReadOnlyList<string> YouTubeTags,
    string InstagramCaption, IReadOnlyList<string> InstagramHashtags, string PinnedComment = "");

/// <summary>One news item behind the topic, numbered as the writer and checker see it.</summary>
public sealed record PackSource(int Number, string Url, string SourceName, string Title, string Summary, int Weight, bool FromSearch);

/// <summary>A draft as it will go out, before it is stored.</summary>
public sealed record ComposedDraft(ContentChannel Channel, string Title, string Body, string Comment,
    IReadOnlyList<string> Tags, IReadOnlyList<string> Lines);

/// <summary>The writer's JSON shape, the finished drafts and their checks. Pure functions, easy to test.</summary>
public static partial class ContentRules
{
    public const int LinkedInTarget = 1300;
    /// <summary>LinkedIn refuses longer posts.</summary>
    public const int LinkedInHardLimit = 3000;
    public const int ScriptMinWords = 110;
    public const int ScriptMaxWords = 160;
    public const int HookMaxWords = 12;
    public const int YouTubeTitleMax = 70;
    public const int YouTubeTitleHardLimit = 100;
    public const int InstagramCaptionLimit = 2200;
    public const int HeadlineMax = 60;
    public const int MaxLinks = 3;
    /// <summary>The comment pinned under a Short or Reel: short enough to show without "read more".</summary>
    public const int PinnedCommentMax = 300;
    /// <summary>The owner's instruction for a rewrite.</summary>
    public const int InstructionMax = 2000;

    /// <summary>
    /// Reads the writer's answer. Every field is required; lists may be short (the checks warn about counts).
    /// Returns null with the problems when the shape is wrong.
    /// </summary>
    public static WrittenPack? Parse(JsonElement root, List<string> errors)
    {
        if (root.ValueKind != JsonValueKind.Object) { errors.Add("the answer is not a JSON object"); return null; }
        var li = Obj(root, "linkedin", errors);
        var sc = Obj(root, "script", errors);
        var yt = Obj(root, "youtube", errors);
        var ig = Obj(root, "instagram", errors);
        if (errors.Count > 0) return null;

        var pack = new WrittenPack(
            Str(li, "linkedin.text", "text", errors), Strings(li, "linkedin.hashtags", "hashtags", errors),
            Str(sc, "script.hook", "hook", errors), Strings(sc, "script.beats", "beats", errors), Str(sc, "script.cta", "cta", errors),
            Strings(sc, "script.headlines", "headlines", errors),
            Str(yt, "youtube.title", "title", errors), Str(yt, "youtube.description", "description", errors), Strings(yt, "youtube.tags", "tags", errors),
            Str(ig, "instagram.caption", "caption", errors), Strings(ig, "instagram.hashtags", "hashtags", errors),
            root.TryGetProperty("pinnedComment", out var pin) && pin.ValueKind == JsonValueKind.String ? pin.GetString()!.Trim() : "");
        if (pack.ScriptBeats.Count == 0) errors.Add("script.beats is empty");
        return errors.Count == 0 ? pack : null;
    }

    /// <summary>
    /// Turns the writer's text into the four drafts: Echo adds the source links, hashtags and source names itself,
    /// so they are always the topic's real links and never invented by the model.
    /// </summary>
    public static IReadOnlyList<ComposedDraft> Compose(WrittenPack w, IReadOnlyList<PackSource> links, LinkPlacement placement, bool allowEmoji)
    {
        string Clean(string s) => StrayLetters.Remove(allowEmoji ? s : StripEmoji(s)).Trim();
        var shown = links.Take(MaxLinks).ToList();
        var urls = string.Join("\n", shown.Select(l => l.Url));
        var liTags = Hashtags(w.LinkedInHashtags, 3);

        var li = new StringBuilder(Clean(w.LinkedInText));
        var comment = "";
        if (shown.Count > 0)
        {
            if (placement == LinkPlacement.Body) li.Append("\n\nSources:\n").Append(urls);
            else comment = "Sources:\n" + urls;
        }
        if (liTags.Count > 0) li.Append("\n\n").Append(string.Join(' ', liTags));

        var script = string.Join("\n\n", new[] { w.ScriptHook }.Concat(w.ScriptBeats).Append(w.ScriptCta)
            .Select(Clean).Where(s => s.Length > 0));
        var headlines = w.ScriptHeadlines.Select(Clean).Where(s => s.Length > 0).Take(4).ToList();

        var yt = new StringBuilder(Clean(w.YouTubeDescription));
        if (shown.Count > 0)
        {
            yt.Append("\n\nSources:");
            foreach (var l in shown) yt.Append("\n- ").Append(l.SourceName).Append(": ").Append(l.Url);
        }
        var ytTags = w.YouTubeTags.Select(t => t.Trim().TrimStart('#')).Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(15).ToList();

        var ig = new StringBuilder(Clean(w.InstagramCaption));
        var names = shown.Select(l => l.SourceName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count > 0) ig.Append("\n\nSources: ").Append(string.Join(", ", names));
        var igTags = Hashtags(w.InstagramHashtags, 8);
        if (igTags.Count > 0) ig.Append("\n\n").Append(string.Join(' ', igTags));

        // Links in comments under Shorts and Reels can't be tapped, so none are kept.
        var pinned = BlankLinesRegex().Replace(LinkRegex().Replace(Clean(w.PinnedComment), ""), "\n\n").Trim();
        pinned = FitPinned(pinned);

        return
        [
            new(ContentChannel.LinkedIn, "", li.ToString(), comment, [], []),
            new(ContentChannel.Script, "", script, "", [], headlines),
            new(ContentChannel.YouTube, Truncate(Clean(w.YouTubeTitle), YouTubeTitleHardLimit), yt.ToString(), pinned, ytTags, []),
            new(ContentChannel.Instagram, "", ig.ToString(), pinned, [], []),
        ];
    }

    /// <summary>
    /// A pinned comment that came out too long keeps its closing question and as many whole sentences before it as fit. Never cut inside
    /// a sentence: half a fact can say something else.
    /// </summary>
    public static string FitPinned(string comment)
    {
        if (comment.Length <= PinnedCommentMax) return comment;
        var sentences = SentenceEndRegex().Split(comment).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var question = sentences.LastOrDefault(s => s.EndsWith('?')) ?? "";
        var kept = new StringBuilder();
        foreach (var s in sentences.Where(s => s != question))
        {
            if (kept.Length + s.Length + question.Length + 3 > PinnedCommentMax) break;
            kept.Append(kept.Length > 0 ? " " : "").Append(s);
        }
        var fitted = $"{kept}\n\n{question}".Trim();
        return fitted.Length is > 0 and <= PinnedCommentMax ? fitted : comment;   // one endless sentence: the owner sees the warning
    }

    [GeneratedRegex(@"(?<=[.!?])\s+")] private static partial Regex SentenceEndRegex();

    /// <summary>Warnings shown next to a draft. They don't block approval; see <see cref="BlockingIssues"/>.</summary>
    public static List<string> Issues(ContentChannel channel, string title, string body, IReadOnlyList<string> tags,
        IReadOnlyList<string> lines, bool allowEmoji, IReadOnlyList<string> bannedWords, string comment = "")
    {
        var issues = new List<string>();
        switch (channel)
        {
            case ContentChannel.LinkedIn:
                if (body.Length > LinkedInTarget) issues.Add($"{body.Length:N0} characters: keep it under {LinkedInTarget:N0}.");
                if (!body.Contains('?')) issues.Add("No question for readers at the end.");
                var count = HashtagRegex().Matches(body).Count;
                if (count != 3) issues.Add($"{count} hashtags: use 3.");
                break;
            case ContentChannel.Script:
                var words = Words(body);
                if (words < ScriptMinWords || words > ScriptMaxWords)
                    issues.Add($"{words} words: aim for 120–150 (45–60 seconds).");
                var hook = body.Split("\n\n", 2)[0];
                if (Words(hook) > HookMaxWords) issues.Add($"The hook is {Words(hook)} words: keep it under {HookMaxWords} (about 3 seconds).");
                if (lines.Count is < 3 or > 4) issues.Add($"{lines.Count} on-screen headlines: use 3–4.");
                if (lines.Any(l => l.Length > HeadlineMax)) issues.Add($"A headline is over {HeadlineMax} characters.");
                break;
            case ContentChannel.YouTube:
                if (title.Length == 0) issues.Add("The title is empty.");
                else if (title.Length > YouTubeTitleMax) issues.Add($"The title is {title.Length} characters: keep it under {YouTubeTitleMax}.");
                if (string.Join(',', tags).Length > 500) issues.Add("Tags are over YouTube's 500 characters.");
                break;
            case ContentChannel.Instagram:
                var tagsIg = HashtagRegex().Matches(body).Count;
                if (tagsIg is < 5 or > 8) issues.Add($"{tagsIg} hashtags: use 5–8.");
                if (body.Length > InstagramCaptionLimit) issues.Add($"The caption is over Instagram's {InstagramCaptionLimit:N0} characters.");
                break;
        }
        if (channel is ContentChannel.YouTube or ContentChannel.Instagram)
        {
            if (comment.Length > PinnedCommentMax) issues.Add($"The pinned comment is {comment.Length} characters: keep it under {PinnedCommentMax}.");
            if (LinkRegex().IsMatch(comment)) issues.Add("The pinned comment has a link: viewers can't tap links in comments there.");
        }
        var all = string.Join('\n', new[] { title, body, comment }.Concat(lines));
        if (!allowEmoji && HasEmoji(all)) issues.Add("Has emoji, but this workspace writes without them (Settings → Writing).");
        foreach (var word in bannedWords.Where(b => b.Length > 0 && Regex.IsMatch(all, $@"(?<![\w-]){Regex.Escape(b)}(?![\w-])", RegexOptions.IgnoreCase)))
            issues.Add($"Uses the banned word \"{word}\".");
        issues.AddRange(AdviceRules.Problems(all));
        return issues;
    }

    /// <summary>Problems that stop approval outright (besides unsupported claims).</summary>
    public static List<string> BlockingIssues(string linkedInBody)
    {
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(linkedInBody)) issues.Add("The LinkedIn post is empty.");
        if (linkedInBody.Length > LinkedInHardLimit) issues.Add($"The LinkedIn post is over LinkedIn's {LinkedInHardLimit:N0} characters.");
        issues.AddRange(AdviceRules.Problems(linkedInBody));
        return issues;
    }

    /// <summary>
    /// Links for the post: one per site, reporting outlets first. Video sites and links that came only from Gemini's
    /// web search go last, so a card's YouTube or aggregator link is used only when nothing better exists.
    /// </summary>
    public static IReadOnlyList<PackSource> RankLinks(IEnumerable<PackSource> sources)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return sources
            .OrderBy(s => IsVideo(s.Url) ? 2 : s.FromSearch ? 1 : 0)
            .ThenByDescending(s => s.Weight)
            .ThenBy(s => s.Number)
            .Where(s => seen.Add(Host(s.Url)))
            .ToList();
    }

    public static bool IsVideo(string url) =>
        Host(url) is "youtube.com" or "m.youtube.com" or "youtu.be" or "tiktok.com" or "instagram.com" or "vimeo.com";

    public static string Host(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host).ToLowerInvariant() : url;

    /// <summary>"AI automation" → "#AIautomation"; at most <paramref name="max"/>, no duplicates.</summary>
    public static List<string> Hashtags(IEnumerable<string> raw, int max) => raw
        .Select(t => new string((t ?? "").Where(char.IsLetterOrDigit).ToArray()))
        .Where(t => t.Length > 0 && !t.All(char.IsDigit))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(max)
        .Select(t => "#" + t)
        .ToList();

    public static int Words(string text) => WordRegex().Matches(text).Count;

    public static bool HasEmoji(string text) => text.EnumerateRunes().Any(IsEmoji);

    public static string StripEmoji(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var r in text.EnumerateRunes())
            if (!IsEmoji(r) && r.Value is not (0xFE0F or 0x200D)) sb.Append(r.ToString());
        return Regex.Replace(sb.ToString(), "[ \t]{2,}", " ");
    }

    private static bool IsEmoji(Rune r) => r.Value is >= 0x1F000 and <= 0x1FAFF or >= 0x2600 and <= 0x27BF or >= 0x2B00 and <= 0x2BFF;

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd();

    private static JsonElement Obj(JsonElement root, string name, List<string> errors)
    {
        if (root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object) return v;
        errors.Add($"{name} is missing");
        return default;
    }

    private static string Str(JsonElement o, string path, string name, List<string> errors)
    {
        if (o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()))
            return v.GetString()!.Trim();
        errors.Add($"{path} is missing or empty");
        return "";
    }

    private static IReadOnlyList<string> Strings(JsonElement o, string path, string name, List<string> errors)
    {
        if (!o.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{path} is not a list");
            return [];
        }
        return v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!.Trim())
            .Where(s => s.Length > 0).ToList();
    }

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"\s*\n\s*\n\s*")]
    private static partial Regex BlankLinesRegex();

    [GeneratedRegex(@"(?<![\w#])#\w+")]
    private static partial Regex HashtagRegex();

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}'’.-]*")]
    private static partial Regex WordRegex();
}
