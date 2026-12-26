using System.Text.RegularExpressions;

namespace SignalDesk.Core.Radar;

/// <summary>Why an item was dropped before the duplicate check.</summary>
public enum DropReason
{
    None = 0,
    Invalid,     // no title or no usable link
    Undated,     // a feed item without a date: its age can't be checked
    TooOld,      // older than the radar window (48 hours)
    Sponsored,   // advertising or partner content
    BannedTopic, // matches the workspace's banned topics
    BlockedSite, // the workspace doesn't use this website
    NotAi,       // the source keeps AI stories only and this one isn't
}

public static partial class NewsFilters
{
    private static readonly string[] SponsoredMarkers =
    [
        "sponsored", "sponsor content", "partner content", "paid post", "paid content", "advertisement",
        "advertorial", "promoted", "brought to you by", "in partnership with",
    ];

    /// <summary>Checks one item. When it passes, publishedAt is the date to store (missing dates allowed only if allowUndated).</summary>
    public static DropReason Check(CollectedItem item, DateTime nowUtc, TimeSpan maxAge, IReadOnlyList<string> bannedTopics,
        bool requireAi, bool allowUndated, out DateTime publishedAt)
    {
        publishedAt = nowUtc;
        if (string.IsNullOrWhiteSpace(item.Title) || UrlCanonicalizer.Canonicalize(item.Url) is null) return DropReason.Invalid;

        if (item.PublishedAt is { } published)
        {
            var utc = published.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(published, DateTimeKind.Utc) : published.ToUniversalTime();
            publishedAt = utc > nowUtc ? nowUtc : utc;   // future dates (time zones, clock skew) count as now
        }
        else if (!allowUndated)
        {
            return DropReason.Undated;
        }

        if (IsTooOld(publishedAt, nowUtc, maxAge)) return DropReason.TooOld;
        if (IsSponsored(item)) return DropReason.Sponsored;
        if (MatchesAny(item, bannedTopics)) return DropReason.BannedTopic;
        if (requireAi && !MentionsAi(item.Title)) return DropReason.NotAi;
        return DropReason.None;
    }

    public static bool IsTooOld(DateTime publishedUtc, DateTime nowUtc, TimeSpan maxAge) => publishedUtc < nowUtc - maxAge;

    public static bool IsSponsored(CollectedItem item)
    {
        var text = $"{item.Title} {item.Summary}".ToLowerInvariant();
        if (SponsoredMarkers.Any(m => text.Contains(m, StringComparison.Ordinal))) return true;
        var path = Uri.TryCreate(item.Url, UriKind.Absolute, out var u) ? u.AbsolutePath.ToLowerInvariant() : "";
        return path.Contains("/sponsored", StringComparison.Ordinal) || path.Contains("/partner-content", StringComparison.Ordinal);
    }

    /// <summary>True when the title or summary contains one of the topics as whole words (any case).</summary>
    public static bool MatchesAny(CollectedItem item, IReadOnlyList<string> topics)
    {
        if (topics.Count == 0) return false;
        var text = $"{item.Title} {item.Summary}";
        foreach (var topic in topics)
        {
            var t = topic.Trim();
            if (t.Length == 0) continue;
            var pattern = $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(t)}(?![\p{{L}}\p{{N}}])";
            if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)))
                return true;
        }
        return false;
    }

    /// <summary>A title about AI: model makers, models, or common AI terms.</summary>
    public static bool MentionsAi(string? title) => !string.IsNullOrWhiteSpace(title) && AiWords().IsMatch(title);

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(ai|a\.i\.|agi|llms?|gpts?|gpt-?\d[\w.\-]*|chatgpt|openai|anthropic|claude|gemini|deepmind|mistral|llama|qwen|deepseek|grok|copilot|perplexity|hugging ?face|codex|cursor|artificial intelligence|machine learning|deep learning|neural|transformers?|diffusion|agents?|agentic|rag|embeddings?|inference|fine-?tun\w*|prompts?|mcp|vibe coding|multimodal|reasoning model)(?![\p{L}\p{N}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AiWords();
}
