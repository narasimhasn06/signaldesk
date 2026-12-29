namespace SignalDesk.Core.Domain;

// Day 11: the employee layer. Echo's settings, timesheet and the reports it has sent.

/// <summary>How Echo reports to the owner, and what it may post without asking (permission L3 only).</summary>
public sealed class EchoSettings
{
    public Guid WorkspaceId { get; set; }
    /// <summary>The daily stand-up on Telegram, at <see cref="StandupAt"/> in the workspace's time zone.</summary>
    public bool StandupEnabled { get; set; } = true;
    /// <summary>"HH:mm".</summary>
    public string StandupAt { get; set; } = "18:00";
    /// <summary>The weekly report email, Mondays at 09:00. Needs <see cref="ReportEmail"/>.</summary>
    public bool ReportEnabled { get; set; } = true;
    public string ReportEmail { get; set; } = "";
    /// <summary>The morning's topics by email too, right after the shift, to <see cref="ReportEmail"/>.</summary>
    public bool TopicsEmailEnabled { get; set; } = true;
    /// <summary>L3: Echo may post a LinkedIn draft by itself only when its topic mentions one of these. Empty = never.</summary>
    public List<string> AutoPostTopics { get; set; } = [];
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>One line of Echo's timesheet. What it cost is in <c>cost_entries</c> (same id in work_entry_id).</summary>
public sealed class WorkEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    /// <summary>One of <see cref="WorkTasks"/>.</summary>
    public string Task { get; set; } = "";
    /// <summary>What it was about, for example the topic's title.</summary>
    public string Title { get; set; } = "";
    public Guid? PackId { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime FinishedAt { get; set; }
    public bool Succeeded { get; set; }
    /// <summary>Calls to Gemini.</summary>
    public int AiCalls { get; set; }
}

public static class WorkTasks
{
    public const string News = "Read the news";
    public const string Topics = "Check sources and build topics";
    public const string Write = "Write and check drafts";
    public const string Rewrite = "Rewrite a draft";
    public const string Check = "Check an edit";
    public const string Voice = "Record voice and face";
    public const string Video = "Edit the Short";
}

public enum EchoReportKind
{
    Standup = 0,
    Weekly = 1,
    /// <summary>The morning's topics by email.</summary>
    Topics = 2,
}

/// <summary>A stand-up or weekly report for one period: one row each, so a restart never sends it twice.</summary>
public sealed class EchoReport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public EchoReportKind Kind { get; set; }
    /// <summary>The local day (stand-up, topics) or the Monday the week starts on (weekly).</summary>
    public DateOnly Period { get; set; }
    public string Text { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public string? Error { get; set; }
}
