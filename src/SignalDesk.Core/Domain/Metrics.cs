namespace SignalDesk.Core.Domain;

// Day 12: how the posts did, read once a day, and what Echo learned from it.

/// <summary>One look at a post's numbers. Null = the channel doesn't give this number (never a zero in its place).</summary>
public sealed class MetricReading
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid PublicationId { get; set; }
    public DateTime ReadAt { get; set; }
    /// <summary>LinkedIn: impressions.</summary>
    public long? Views { get; set; }
    public long? Reach { get; set; }
    public long? Likes { get; set; }
    public long? Comments { get; set; }
    public long? Shares { get; set; }
    public long? Saves { get; set; }
    /// <summary>"echo", or the id of the user who typed the numbers in.</summary>
    public string By { get; set; } = "echo";
}

/// <summary>A channel's followers (YouTube: subscribers) on one day.</summary>
public sealed class FollowerReading
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public ContentChannel Channel { get; set; }
    public DateTime ReadAt { get; set; }
    public long Followers { get; set; }
}

/// <summary>When Echo last read the numbers, and what it could not read.</summary>
public sealed class MetricsState
{
    public Guid WorkspaceId { get; set; }
    public DateTime LastReadAt { get; set; }
    public List<string> Notes { get; set; } = [];
}

/// <summary>One weekly look at the scoring weights; Before equals After when nothing was changed.</summary>
public sealed class WeightReview
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public DateTime At { get; set; }
    /// <summary>Recency, sources, depth, fit, novelty.</summary>
    public List<int> Before { get; set; } = [];
    public List<int> After { get; set; } = [];
    public int Stories { get; set; }
    public string Reason { get; set; } = "";
}
