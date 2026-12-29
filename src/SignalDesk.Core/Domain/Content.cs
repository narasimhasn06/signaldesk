namespace SignalDesk.Core.Domain;

// Day 5: content packs. A picked topic becomes four drafts (LinkedIn post, Short script, YouTube text, Instagram caption),
// every factual claim in them is checked against the topic's sources, and the owner approves before anything is published.

public enum ContentChannel
{
    LinkedIn = 0,
    /// <summary>The 45–60 s Short script plus its on-screen headlines.</summary>
    Script = 1,
    YouTube = 2,
    Instagram = 3,
}

public enum PackStatus
{
    /// <summary>The writer is working on it.</summary>
    Writing = 0,
    /// <summary>At least one claim has no source: approval is blocked until it is edited out.</summary>
    NeedsFixes = 1,
    AwaitingApproval = 2,
    /// <summary>Approved, but this workspace can't publish (L1, fictional, or no channel connected yet).</summary>
    ReadyToPublish = 3,
    Publishing = 4,
    Published = 5,
    PublishFailed = 6,
    /// <summary>The writer failed and nothing usable was produced.</summary>
    Failed = 7,
    /// <summary>The owner decided not to use it. Nothing was posted; it can be brought back.</summary>
    Discarded = 8,
}

public enum ClaimVerdict
{
    Supported = 0,
    Unsupported = 1,
}

/// <summary>Where the source links of a LinkedIn post go.</summary>
public enum LinkPlacement
{
    /// <summary>At the end of the post (default).</summary>
    Body = 0,
    /// <summary>In a first comment Echo adds right after posting.</summary>
    FirstComment = 1,
}

public sealed class ContentPack
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    /// <summary>One pack per topic; Regenerate writes new draft versions into the same pack.</summary>
    public Guid TopicId { get; set; }
    public PackStatus Status { get; set; } = PackStatus.Writing;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>"gemini:{model}" or "template" (no Gemini key, or Gemini failed).</summary>
    public string WrittenBy { get; set; } = "";
    /// <summary>"gemini+numbers" or "numbers": how the claims were checked.</summary>
    public string CheckedBy { get; set; } = "";
    public DateTime? CheckedAt { get; set; }
    /// <summary>What the writer or checker wants the owner to know (fallbacks, limits).</summary>
    public List<string> Notes { get; set; } = [];

    public long? TelegramMessageId { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    /// <summary>A user id, or "telegram:{chat id}".</summary>
    public string? ApprovedBy { get; set; }
    public string? ApprovedVia { get; set; }
    /// <summary>Why the pack stopped at ready to publish, or why publishing failed.</summary>
    public string? StatusReason { get; set; }

    // Day 8: the Short (script, YouTube and Instagram texts, and the finished video) is approved on its own, so the
    // LinkedIn post can go out first. The approval belongs to one finished Short; a newer one needs a new approval.
    public DateTime? VideoApprovedAt { get; set; }
    public string? VideoApprovedBy { get; set; }
    public string? VideoApprovedVia { get; set; }
    public Guid? VideoCompositionId { get; set; }

    public List<Draft> Drafts { get; set; } = [];
    public List<ContentClaim> Claims { get; set; } = [];
}

/// <summary>One version of one channel's text. Edits and regenerations add versions; the newest is current.</summary>
public sealed class Draft
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PackId { get; set; }
    public ContentChannel Channel { get; set; }
    public int Version { get; set; } = 1;
    public bool IsCurrent { get; set; } = true;
    /// <summary>YouTube title; empty for the other channels.</summary>
    public string Title { get; set; } = "";
    /// <summary>The post, the spoken script, the YouTube description or the Instagram caption, as it will go out.</summary>
    public string Body { get; set; } = "";
    /// <summary>LinkedIn: the first comment with the source links (when links go in the first comment).</summary>
    public string Comment { get; set; } = "";
    /// <summary>YouTube tags; Instagram and LinkedIn hashtags are part of the body.</summary>
    public List<string> Tags { get; set; } = [];
    /// <summary>Script: the 3–4 on-screen headline lines for the visual half.</summary>
    public List<string> Lines { get; set; } = [];
    public DateTime CreatedAt { get; set; }
    /// <summary>"echo" for the writer, else a user id or "telegram:{chat id}".</summary>
    public string CreatedBy { get; set; } = "echo";
    /// <summary>"writer", "regenerate" or "edit".</summary>
    public string Origin { get; set; } = "writer";
}

/// <summary>A factual statement found in a draft, and whether a source backs it.</summary>
public sealed class ContentClaim
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PackId { get; set; }
    public ContentChannel Channel { get; set; }
    public string Text { get; set; } = "";
    public ClaimVerdict Verdict { get; set; }
    public string? SourceUrl { get; set; }
    public string Reason { get; set; } = "";
    /// <summary>"gemini" or "numbers".</summary>
    public string CheckedBy { get; set; } = "";
    public DateTime CheckedAt { get; set; }
}

/// <summary>A workspace's connected account on a channel. The token is stored encrypted (ASP.NET Data Protection).</summary>
public sealed class ChannelConnection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    /// <summary>"linkedin", "youtube" or "instagram".</summary>
    public string Channel { get; set; } = "";
    /// <summary>LinkedIn: the member URN (urn:li:person:…), the post author. YouTube: the channel id (UC…). Instagram: the IG user id (17841…).</summary>
    public string AccountId { get; set; } = "";
    public string AccountName { get; set; } = "";
    /// <summary>The access token (LinkedIn, Instagram) or refresh token (YouTube), encrypted. Never sent to the browser.</summary>
    public string ProtectedToken { get; set; } = "";
    public string Scopes { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    public DateTime ConnectedAt { get; set; }
    public string ConnectedBy { get; set; } = "";
    public DateTime? LastUsedAt { get; set; }
}

/// <summary>A draft that went out: the post's id and link on the channel, or the error.</summary>
public sealed class Publication
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    /// <summary>Echo's pack, or null for the owner's own video.</summary>
    public Guid? PackId { get; set; }
    /// <summary>Day 13: the owner's own video, or null for a pack.</summary>
    public Guid? UploadId { get; set; }
    public Guid DraftId { get; set; }
    public ContentChannel Channel { get; set; }
    public bool Succeeded { get; set; }
    /// <summary>LinkedIn: urn:li:share:… or urn:li:ugcPost:….</summary>
    public string? ExternalId { get; set; }
    public string? Url { get; set; }
    /// <summary>LinkedIn first comment with the links, when that placement is used.</summary>
    public string? CommentId { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    /// <summary>Day 9 (YouTube): the finished Short that was uploaded.</summary>
    public Guid? CompositionId { get; set; }
    /// <summary>Day 9 (YouTube): private, unlisted or public, as last read from YouTube.</summary>
    public string? Privacy { get; set; }
    /// <summary>Day 9 (YouTube): when YouTube makes a scheduled video public.</summary>
    public DateTime? ScheduledAt { get; set; }
    /// <summary>Day 12 (YouTube): when the video went public; null while it is private or unlisted.</summary>
    public DateTime? PublicAt { get; set; }
    /// <summary>Day 9 (YouTube): when the video's status was last read back from YouTube.</summary>
    public DateTime? CheckedAt { get; set; }
    /// <summary>Day 13 (YouTube): when the owner was told that a video meant to be public is still private.</summary>
    public DateTime? StillPrivateToldAt { get; set; }
    /// <summary>Day 9 (YouTube): the Short's thumbnail was sent to YouTube.</summary>
    public bool ThumbnailSet { get; set; }
    /// <summary>Day 13 (YouTube): since when the thumbnail waits for YouTube to finish processing the video; null = nothing is waiting.</summary>
    public DateTime? ThumbnailWaitingSince { get; set; }
    /// <summary>Day 9 (YouTube): the playlist the video was added to.</summary>
    public string? PlaylistId { get; set; }

    /// <summary>Day 12 (LinkedIn): when Echo asked the owner for this post's numbers.</summary>
    public DateTime? NumbersAskedAt { get; set; }

    /// <summary>Day 12: takes over what YouTube says about who can watch the video.</summary>
    public void SeeOnYouTube(string? privacy, DateTime? publishAt, DateTime? publishedAt, DateTime now)
    {
        Privacy = privacy ?? Privacy;
        if (publishAt is not null) ScheduledAt = publishAt;
        if (Privacy != "public") PublicAt = null;
        else PublicAt ??= publishedAt ?? now;
    }
}

/// <summary>How a workspace's posts are written and published.</summary>
public sealed class ContentSettings
{
    public Guid WorkspaceId { get; set; }
    public LinkPlacement LinkPlacement { get; set; } = LinkPlacement.Body;
    /// <summary>Off: Echo writes without emoji (and strips any the model adds).</summary>
    public bool AllowEmoji { get; set; }
    /// <summary>Day 9: every YouTube upload is added to this playlist of the connected channel (null = none).</summary>
    public string? YouTubePlaylistId { get; set; }
    public string? YouTubePlaylistTitle { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>ASP.NET Data Protection key ring, kept in Postgres so encrypted tokens survive container rebuilds.</summary>
public sealed class DataProtectionKeyRow
{
    public int Id { get; set; }
    public string? FriendlyName { get; set; }
    public string? Xml { get; set; }
}

public enum ScheduleStatus
{
    /// <summary>Waiting for its time.</summary>
    Scheduled = 0,
    /// <summary>The scheduler is publishing it now.</summary>
    Publishing = 1,
    Done = 2,
    Failed = 3,
    Cancelled = 4,
}

/// <summary>
/// Day 10: one channel of a pack, to go out at a set time (or as soon as possible, for Instagram's "Publish now"). The
/// scheduler publishes due posts every 30 seconds with the same checks as the buttons, so an approval withdrawn by an edit
/// stops it. The result is a row in <c>publications</c>.
/// </summary>
public sealed class ScheduledPost
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid? PackId { get; set; }
    /// <summary>Day 13: the owner's own video, or null for a pack.</summary>
    public Guid? UploadId { get; set; }
    public ContentChannel Channel { get; set; }
    public DateTime DueAt { get; set; }
    /// <summary>Day 13 (YouTube): the video goes up at DueAt as private, and YouTube makes it public at this time.</summary>
    public DateTime? PublishAt { get; set; }
    public ScheduleStatus Status { get; set; } = ScheduleStatus.Scheduled;
    /// <summary>YouTube: private, unlisted or public.</summary>
    public string? Privacy { get; set; }
    /// <summary>Instagram: the Reel also shows in the profile grid (feed), not only in the Reels tab.</summary>
    public bool ShareToFeed { get; set; } = true;
    /// <summary>What happened: the channel's message, or why it failed or was cancelled.</summary>
    public string? Note { get; set; }
    public Guid? PublicationId { get; set; }
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}
