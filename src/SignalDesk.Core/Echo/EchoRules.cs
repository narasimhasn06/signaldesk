using System.Globalization;
using System.Text.RegularExpressions;
using SignalDesk.Core.Domain;

namespace SignalDesk.Core.Echo;

/// <summary>What Echo got done in one day.</summary>
public sealed record DayWork(int Stories, int Shortlisted, int Picked, int Drafted, int Shorts, IReadOnlyList<string> Published, IReadOnlyList<string> Failed, int Uploaded = 0)
{
    public static readonly DayWork None = new(0, 0, 0, 0, 0, [], []);
    public bool Any => Stories + Shortlisted + Picked + Drafted + Shorts + Published.Count + Failed.Count + Uploaded > 0;
}

/// <summary>Something only the owner can do. Link is a path in the web app.</summary>
public sealed record WaitingItem(string Text, string Link);

public sealed record UpcomingPost(string Channel, string Title, DateTime AtLocal);

public sealed record Standup(DateOnly Day, string Yesterday, string Today, IReadOnlyList<string> Next, IReadOnlyList<WaitingItem> Waiting, string? Paused);

/// <summary>Day 11: the stand-up's wording, from plain counts, so it can be tested without a database.</summary>
public static class StandupRules
{
    public static string Line(DayWork d)
    {
        if (!d.Any) return "Nothing to report.";
        var parts = new List<string>();
        if (d.Stories > 0) parts.Add($"read {d.Stories} new {(d.Stories == 1 ? "story" : "stories")}");
        if (d.Shortlisted > 0) parts.Add($"shortlisted {d.Shortlisted}");
        if (d.Picked > 0) parts.Add($"{d.Picked} picked by you");
        if (d.Drafted > 0) parts.Add($"drafted {d.Drafted}");
        if (d.Shorts > 0) parts.Add($"made {d.Shorts} Short{(d.Shorts == 1 ? "" : "s")}");
        if (d.Published.Count > 0) parts.Add($"published {d.Published.Count} ({string.Join(", ", d.Published.GroupBy(c => c).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key))})");
        if (d.Uploaded > 0) parts.Add($"uploaded {d.Uploaded} Short{(d.Uploaded == 1 ? "" : "s")} to YouTube (not public yet)");
        if (d.Failed.Count > 0) parts.Add($"{d.Failed.Count} failed to publish ({string.Join(", ", d.Failed.Distinct())})");
        var text = string.Join(", ", parts);
        return parts.Count == 0 ? "Nothing to report." : char.ToUpperInvariant(text[0]) + text[1..] + ".";
    }

    public static Standup Compose(DateOnly day, DayWork yesterday, DayWork today, IReadOnlyList<UpcomingPost> upcoming, IReadOnlyList<WaitingItem> waiting, string? paused) =>
        new(day, Line(yesterday), Line(today),
            upcoming.OrderBy(u => u.AtLocal).Select(u =>
                $"{u.Channel}: {u.Title}, {(DateOnly.FromDateTime(u.AtLocal) == day ? "today" : u.AtLocal.ToString("d MMM", CultureInfo.InvariantCulture))} at {u.AtLocal:HH:mm}").ToList(),
            waiting, paused);
}

/// <summary>
/// Day 11: permission L3. Echo may post a LinkedIn draft without asking, but only a low-risk one: every claim backed, both checks
/// done, a high trust score, a topic on the owner's list and at most one post a day. Anything else waits for approval, as in L2.
/// It is announced on Telegram half an hour before, so the owner can still stop it.
/// </summary>
public static class AutoPostRules
{
    public const int MinTrust = 90;
    public static readonly TimeSpan Notice = TimeSpan.FromMinutes(30);
    public const int FromHour = 9;
    public const int UntilHour = 20;

    public sealed record Input(WorkspaceKind Kind, PermissionLevel Level, bool Paused, bool Ready, string WrittenBy, string CheckedBy, int? Trust,
        string TopicText, IReadOnlyList<string> AllowedTopics, bool OtherPostThatDay);

    /// <summary>Null when Echo may post it; otherwise why it waits for the owner.</summary>
    public static string? WhyNot(Input i)
    {
        if (i.Level != PermissionLevel.L3) return "this workspace doesn't allow posting without approval";
        if (i.Kind != WorkspaceKind.Real) return "a fictional workspace never publishes";
        if (i.Paused) return "Echo is paused";
        if (i.AllowedTopics.Count == 0) return "your list of allowed topics is empty";
        if (!i.AllowedTopics.Any(t => Mentions(i.TopicText, t))) return "the topic is not on your list of allowed topics";
        if (!i.WrittenBy.StartsWith("gemini", StringComparison.Ordinal) || !i.CheckedBy.Contains("gemini", StringComparison.Ordinal)) return "the full check could not run";
        if (!i.Ready) return "a line needs your eye first";
        if (i.Trust is null || i.Trust < MinTrust) return $"trust {i.Trust?.ToString(CultureInfo.InvariantCulture) ?? "unknown"} is below {MinTrust}";
        if (i.OtherPostThatDay) return "another LinkedIn post already goes out that day";
        return null;
    }

    public static bool Mentions(string text, string topic) => topic.Trim().Length > 0
        && Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(topic.Trim())}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Half an hour from now, moved into 09:00-20:00 local time.</summary>
    public static DateTime DueLocal(DateTime nowLocal)
    {
        var at = nowLocal + Notice;
        if (at.Hour < FromHour) return at.Date.AddHours(FromHour);
        return at.Hour >= UntilHour ? at.Date.AddDays(1).AddHours(FromHour) : at;
    }
}

/// <summary>Local days and weeks as UTC ranges.</summary>
public static class LocalTime
{
    public static TimeZoneInfo Zone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    public static DateTime ToLocal(DateTime utc, string zone) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone(zone));

    public static DateTime ToUtc(DateOnly day, TimeOnly at, string zone) => ToUtc(day.ToDateTime(at), zone);

    public static DateTime ToUtc(DateTime local, string zone)
    {
        var tz = Zone(zone);
        var l = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(tz.IsInvalidTime(l) ? l.AddHours(1) : l, tz);
    }

    public static (DateTime From, DateTime To) Range(DateOnly from, int days, string zone) =>
        (ToUtc(from, TimeOnly.MinValue, zone), ToUtc(from.AddDays(days), TimeOnly.MinValue, zone));

    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static bool TryTime(string? text, out TimeOnly at) => TimeOnly.TryParseExact(text?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
}
