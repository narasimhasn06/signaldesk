namespace SignalDesk.Infrastructure.Radar;

/// <summary>Day 3 news radar settings (section "Radar"). Only ShiftKey comes from .env (ECHO_SHIFT_KEY).</summary>
public sealed class RadarOptions
{
    public const string Section = "Radar";
    public const string HttpClient = "radar";
    public const string NoRedirectClient = "radar-no-redirect";
    public const string GeminiClient = "gemini";
    public const string ShiftKeyHeader = "X-Echo-Key";

    /// <summary>The key n8n sends in the X-Echo-Key header to start the scheduled shift. Empty = scheduled start switched off.</summary>
    public string ShiftKey { get; set; } = "";
    /// <summary>Keep news published within this many hours.</summary>
    public int MaxAgeHours { get; set; } = 48;
    /// <summary>Near-same titles further apart than this are different stories.</summary>
    public int DedupeWindowHours { get; set; } = 72;
    /// <summary>Jaccard index (shared key words / all key words) at or above which two titles are one story.</summary>
    public double TitleSimilarityThreshold { get; set; } = 0.6;
    public int PerSourceTimeoutSeconds { get; set; } = 25;
    public int GroundedSearchTimeoutSeconds { get; set; } = 150;
    public int MaxParallelSources { get; set; } = 4;
    public int MaxItemsPerSource { get; set; } = 40;
    /// <summary>How many Hacker News top stories are read before the AI keyword filter.</summary>
    public int HackerNewsTopStories { get; set; } = 60;
    /// <summary>A shift still "running" after this long is treated as crashed, so a new one may start.</summary>
    public int StaleShiftMinutes { get; set; } = 15;
    /// <summary>
    /// Day 10: the deployed API starts the morning shift itself (no n8n): every day at DailyAt in TimeZone, once.
    /// Off locally, where n8n calls /api/shifts/start.
    /// </summary>
    public bool TimerEnabled { get; set; }
    public string DailyAt { get; set; } = "06:30";
    public string TimeZone { get; set; } = "Asia/Kolkata";
    public string UserAgent { get; set; } = "SignalDesk-Echo/1.0 (+https://github.com/narasimhasn06/signaldesk)";
}
