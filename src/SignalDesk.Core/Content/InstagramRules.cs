using System.Text.RegularExpressions;

namespace SignalDesk.Core.Content;

/// <summary>
/// Day 10: what Instagram's Content Publishing API accepts for a Reel. Captions are at most 2,200 characters with at most
/// 30 hashtags and 20 @mentions; a Reel runs 3 seconds to 15 minutes; Meta fetches the video and the cover from public
/// https links. A container's status_code is IN_PROGRESS, FINISHED, PUBLISHED, ERROR or EXPIRED.
/// </summary>
public static partial class InstagramRules
{
    public const int CaptionLimit = ContentRules.InstagramCaptionLimit;
    public const int MaxHashtags = 30;
    public const int MaxMentions = 20;
    public const double MinSeconds = 3;
    public const double MaxSeconds = 15 * 60;

    public static readonly string[] Waiting = ["IN_PROGRESS"];
    public static readonly string[] Failed = ["ERROR", "EXPIRED"];

    [GeneratedRegex(@"(?<![\w&])#[\p{L}\p{N}_]+")]
    private static partial Regex HashtagRegex();

    [GeneratedRegex(@"(?<![\w.])@[A-Za-z0-9_.]+")]
    private static partial Regex MentionRegex();

    public static int Hashtags(string caption) => HashtagRegex().Matches(caption ?? "").Count;

    public static int Mentions(string caption) => MentionRegex().Matches(caption ?? "").Count;

    /// <summary>The caption as it goes out: trimmed, and cut at a word with "…" if over the limit.</summary>
    public static string Caption(string? body)
    {
        var text = (body ?? "").Replace("\r\n", "\n").Trim();
        if (text.Length <= CaptionLimit) return text;
        var cut = text[..(CaptionLimit - 1)];
        var space = cut.LastIndexOfAny([' ', '\n']);
        return (space > CaptionLimit / 2 ? cut[..space] : cut).TrimEnd() + "…";
    }

    /// <summary>What stops a Reel from being published (empty when it can go).</summary>
    public static List<string> Problems(string caption, double seconds, string? videoUrl)
    {
        var issues = new List<string>();
        if (!IsPublicUrl(videoUrl))
            issues.Add("The Short has no public https link (R2_PUBLIC_BASE_URL), so Instagram cannot fetch it.");
        if (seconds is > 0 and < MinSeconds) issues.Add($"Instagram Reels must be at least {MinSeconds:0} seconds long.");
        if (seconds > MaxSeconds) issues.Add("Instagram Reels published through the API can be at most 15 minutes long.");
        if (caption.Length > CaptionLimit) issues.Add($"The caption is over Instagram's {CaptionLimit:N0} characters.");
        var tags = Hashtags(caption);
        if (tags > MaxHashtags) issues.Add($"The caption has {tags} hashtags; Instagram allows {MaxHashtags}.");
        var mentions = Mentions(caption);
        if (mentions > MaxMentions) issues.Add($"The caption has {mentions} @mentions; Instagram allows {MaxMentions}.");
        return issues;
    }

    public static bool IsPublicUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && !u.IsLoopback;

    public static int Remaining(int used, int total) => Math.Max(0, total - Math.Max(0, used));
}

/// <summary>Day 10: when a post may be scheduled, and the week the calendar shows.</summary>
public static class ScheduleRules
{
    /// <summary>A little slack so "now" from a browser clock that runs behind is still accepted.</summary>
    public static readonly TimeSpan PastSlack = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan MaxAhead = TimeSpan.FromDays(60);
    /// <summary>A post still Publishing after this long was cut off (a restart): it is marked failed, never retried blind.</summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(20);

    public static string? Problem(DateTime at, DateTime now)
    {
        if (at < now - PastSlack) return "Pick a time in the future.";
        if (at > now + MaxAhead) return "Posts can be scheduled at most 60 days ahead.";
        return null;
    }

    public static DateTime Utc(DateTime at) => at.Kind switch
    {
        DateTimeKind.Utc => at,
        DateTimeKind.Local => at.ToUniversalTime(),
        _ => DateTime.SpecifyKind(at, DateTimeKind.Utc),
    };

    /// <summary>Monday 00:00 of the week holding <paramref name="day"/> (in the caller's own offset), as UTC.</summary>
    public static (DateTime From, DateTime To) Week(DateTime day, int offsetMinutes = 0)
    {
        var local = day.AddMinutes(offsetMinutes).Date;
        var monday = local.AddDays(-(((int)local.DayOfWeek + 6) % 7));
        var from = DateTime.SpecifyKind(monday.AddMinutes(-offsetMinutes), DateTimeKind.Utc);
        return (from, from.AddDays(7));
    }
}
