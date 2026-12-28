namespace SignalDesk.Core.Domain;

// Day 3: the news radar. Echo's morning shift reads every enabled source of a workspace,
// keeps the AI news of the last 48 hours, removes duplicates and stores the rest in news_items.

public enum SourceKind
{
    /// <summary>An RSS 2.0 or Atom feed.</summary>
    Rss = 0,
    /// <summary>Hacker News top stories through the official Firebase API, AI keywords only.</summary>
    HackerNews = 1,
    /// <summary>New AI repositories through the GitHub search API (GitHub has no trending API).</summary>
    GitHubTrending = 2,
    /// <summary>One Gemini call with Google Search grounding; keeps only items with a real source URL.</summary>
    GroundedSearch = 3,
}

public enum SourceCategory
{
    Vendor = 0,
    News = 1,
    Developer = 2,
    Search = 3,
}

public enum ShiftStatus
{
    Running = 0,
    /// <summary>Every source answered (skipped ones don't count against it).</summary>
    Succeeded = 1,
    /// <summary>At least one source failed, the rest were stored.</summary>
    Partial = 2,
    /// <summary>No source answered.</summary>
    Failed = 3,
}

public enum ShiftTrigger
{
    Manual = 0,
    Schedule = 1,
}

/// <summary>One place Echo reads news from, per workspace. Editable in Settings.</summary>
public sealed class Source
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public required string Name { get; set; }
    public SourceKind Kind { get; set; }
    public SourceCategory Category { get; set; }
    /// <summary>Feed URL, or the API URL for Hacker News and GitHub ({since} becomes a date). Empty for grounded search.</summary>
    public string Url { get; set; } = "";
    /// <summary>1 (low) to 5 (high): how much a story from here counts when topics are scored (Day 4).</summary>
    public int Weight { get; set; } = 3;
    public bool Enabled { get; set; } = true;
    /// <summary>Keep only titles that mention AI (for broad feeds such as Hacker News or a company blog).</summary>
    public bool RequireAiKeywords { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? LastRunAt { get; set; }
    /// <summary>"ok", "failed" or "skipped" after the last shift.</summary>
    public string? LastStatus { get; set; }
    public string? LastError { get; set; }
    public int LastItemCount { get; set; }
    public int ConsecutiveFailures { get; set; }
}

/// <summary>One news story, after duplicates are merged. Sources lists every source that carried it.</summary>
public sealed class NewsItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    /// <summary>The shift that first found it.</summary>
    public Guid ShiftId { get; set; }
    public required string Title { get; set; }
    public string Summary { get; set; } = "";
    public required string Url { get; set; }
    /// <summary>Lower-case host, https, no tracking parameters: the duplicate check uses it.</summary>
    public required string CanonicalUrl { get; set; }
    /// <summary>The title reduced to its key words, for the near-duplicate check.</summary>
    public string TitleKey { get; set; } = "";
    public DateTime PublishedAt { get; set; }
    public DateTime FirstSeenAt { get; set; }
    /// <summary>A search result without a date is stored as published when it was found; until its page gives a date, the age isn't known.</summary>
    public bool DateUnknown => Origin == SourceKind.GroundedSearch && PublishedAt == FirstSeenAt;
    public List<string> SourceNames { get; set; } = [];
    public int SourceCount { get; set; } = 1;
    public int MaxSourceWeight { get; set; } = 3;
    /// <summary>Day 4: links of the same story from other sites, kept when duplicates merge (up to 5).</summary>
    public List<string> AlsoUrls { get; set; } = [];
    /// <summary>The kind of the first source that found it (Rss, HackerNews, GitHubTrending, GroundedSearch).</summary>
    public SourceKind Origin { get; set; }
    /// <summary>Day 4: Gemini embedding of title + summary (768 numbers), null until embedded.</summary>
    public float[]? Embedding { get; set; }
}

/// <summary>One run of Echo's morning shift for one workspace.</summary>
public sealed class Shift
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public ShiftTrigger Trigger { get; set; }
    /// <summary>A user id, or "n8n" for the scheduled run.</summary>
    public required string StartedBy { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public ShiftStatus Status { get; set; } = ShiftStatus.Running;
    public int SourcesTotal { get; set; }
    public int SourcesFailed { get; set; }
    public int SourcesSkipped { get; set; }
    /// <summary>Items the sources returned before any filter.</summary>
    public int ItemsFetched { get; set; }
    /// <summary>Dropped: too old, sponsored, banned topic, no date, broken link.</summary>
    public int ItemsFiltered { get; set; }
    /// <summary>Stored as new news items.</summary>
    public int ItemsNew { get; set; }
    /// <summary>Already known (same link or near-same title): their source was added to the existing item.</summary>
    public int ItemsMerged { get; set; }
    /// <summary>JSON: per-source results and filter counts.</summary>
    public string Details { get; set; } = "{}";
}
