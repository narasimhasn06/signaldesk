using System.Text;
using System.Text.RegularExpressions;

namespace SignalDesk.Core.Content;

/// <summary>What is sent to videos.insert: snippet (title, description, tags, category, language) and status.</summary>
public sealed record YouTubeMetadata(string Title, string Description, IReadOnlyList<string> Tags, string CategoryId, string? Language,
    string Privacy, DateTime? PublishAt, bool ContainsSyntheticMedia)
{
    public bool MadeForKids { get; init; }
}

/// <summary>
/// Day 9: the rules for a Short on YouTube. YouTube refuses titles over 100 characters, descriptions over 5,000 bytes,
/// tags over 500 characters in all, and the characters &lt; and &gt; anywhere in them. A video counts as a Short when it is
/// vertical and at most 3 minutes long; #Shorts in the description helps YouTube file it.
/// </summary>
public static partial class YouTubeRules
{
    public const int TitleMax = 100;
    public const int DescriptionMaxBytes = 5000;
    public const int TagsMaxCharacters = 500;
    public const double ShortMaxSeconds = 180;
    public const string ShortsTag = "#Shorts";
    /// <summary>Science &amp; Technology.</summary>
    public const string DefaultCategory = "28";
    /// <summary>YouTube refuses custom thumbnails over 2 MB.</summary>
    public const int ThumbnailMaxBytes = 2 * 1024 * 1024;
    public static readonly string[] Privacies = ["private", "unlisted", "public"];
    /// <summary>YouTube wants a scheduled time a little in the future; 15 minutes keeps clear of clock drift and upload time.</summary>
    public static readonly TimeSpan MinScheduleLead = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Builds the upload metadata from the YouTube draft. A scheduled video must be private until its time
    /// (YouTube publishes it then), so a publish time always forces "private". AI disclosure is always on:
    /// every Short has a cloned voice, and on some channels a lip-synced face.
    /// </summary>
    public static YouTubeMetadata Build(string title, string description, IReadOnlyList<string> tags, string? language,
        string privacy, DateTime? publishAt, string categoryId = DefaultCategory, bool addShortsTag = true)
    {
        var t = Truncate(Collapse(Strip(title)), TitleMax);
        var d = Strip(description).Trim();
        if (addShortsTag && !d.Contains(ShortsTag, StringComparison.OrdinalIgnoreCase) && !t.Contains(ShortsTag, StringComparison.OrdinalIgnoreCase))
        {
            const string tail = "\n\n" + ShortsTag;
            d = d.Length == 0 ? ShortsTag : TruncateBytes(d, DescriptionMaxBytes - Encoding.UTF8.GetByteCount(tail)) + tail;
        }
        else d = TruncateBytes(d, DescriptionMaxBytes);
        var p = publishAt is not null ? "private" : Privacies.Contains(privacy) ? privacy : "private";
        return new YouTubeMetadata(t, d, FitTags(tags), categoryId, string.IsNullOrWhiteSpace(language) ? null : language.Trim(), p,
            publishAt, ContainsSyntheticMedia: true);
    }

    /// <summary>Reasons the upload can't go ahead (empty = fine). Duration in seconds of the finished Short.</summary>
    public static List<string> Problems(YouTubeMetadata m, double durationSeconds, DateTime now)
    {
        var problems = new List<string>();
        if (m.Title.Length == 0) problems.Add("The YouTube title is empty: write one in the YouTube tab.");
        if (durationSeconds > ShortMaxSeconds)
            problems.Add($"The Short is {durationSeconds:0} seconds: YouTube counts only videos up to {ShortMaxSeconds:0} seconds as Shorts.");
        if (m.PublishAt is { } at && at < now + MinScheduleLead)
            problems.Add($"Pick a publish time at least {MinScheduleLead.TotalMinutes:0} minutes from now.");
        return problems;
    }

    /// <summary>Uploads left in the rolling 24 hours (a guard so a mistake can't flood the channel).</summary>
    public static int Remaining(int uploadsInLast24Hours, int maxPerDay) => Math.Max(0, maxPerDay - uploadsInLast24Hours);

    public static string ShortUrl(string videoId) => $"https://youtube.com/shorts/{videoId}";

    public static string StudioUrl(string videoId) => $"https://studio.youtube.com/video/{videoId}/edit";

    /// <summary>
    /// The 11-character video id in a YouTube link (shorts/, youtu.be/, watch?v=, YouTube Studio), or null.
    /// Used when the owner uploads a Short by hand and pastes its link.
    /// </summary>
    public static string? VideoId(string? link)
    {
        if (string.IsNullOrWhiteSpace(link)) return null;
        var m = VideoLink().Match(link.Trim());
        return m.Success ? m.Groups["id"].Value : null;
    }

    /// <summary>
    /// Tags as YouTube counts them: commas between tags count, and a tag with a space is counted with its quotes.
    /// Tags are taken in order until the next one would pass 500 characters.
    /// </summary>
    public static List<string> FitTags(IEnumerable<string> tags)
    {
        var kept = new List<string>();
        var used = 0;
        foreach (var raw in tags)
        {
            var tag = Collapse(Strip(raw).Replace(",", " ")).TrimStart('#').Trim();
            if (tag.Length == 0 || kept.Contains(tag, StringComparer.OrdinalIgnoreCase)) continue;
            var cost = TagCost(tag) + (kept.Count > 0 ? 1 : 0);
            if (used + cost > TagsMaxCharacters) break;
            kept.Add(tag);
            used += cost;
        }
        return kept;
    }

    public static int TagCost(string tag) => tag.Length + (tag.Contains(' ') ? 2 : 0);

    private static string Strip(string s) => (s ?? "").Replace("<", "").Replace(">", "");

    private static string Collapse(string s) => Spaces().Replace(s, " ").Trim();

    private static string Truncate(string s, int max)
    {
        if (s.Length <= max) return s;
        var cut = s[..(max - 1)];
        var space = cut.LastIndexOf(' ');
        return (space > max / 2 ? cut[..space] : cut).TrimEnd() + "…";
    }

    private static string TruncateBytes(string s, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(s) <= maxBytes) return s;
        var sb = new StringBuilder();
        var used = 0;
        foreach (var rune in s.EnumerateRunes())
        {
            var n = rune.Utf8SequenceLength;
            if (used + n > maxBytes - 3) break;
            sb.Append(rune.ToString());
            used += n;
        }
        return sb.ToString().TrimEnd() + "…";
    }

    [GeneratedRegex(@"^(?:https?://)?(?:www\.|m\.)?(?:youtube\.com/(?:shorts/|watch\?(?:.*&)?v=|live/)|youtu\.be/|studio\.youtube\.com/video/)(?<id>[A-Za-z0-9_-]{11})(?:[/?&#].*)?$")]
    private static partial Regex VideoLink();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
