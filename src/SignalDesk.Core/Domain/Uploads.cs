namespace SignalDesk.Core.Domain;

/// <summary>
/// Day 13: a finished video the owner made outside Echo. One card with everything both channels need; one approval publishes it.
/// The results are rows in <c>publications</c>, the waiting ones in <c>scheduled_posts</c>.
/// </summary>
public sealed class Upload
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    /// <summary>The name of the video file on the owner's computer.</summary>
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "video/mp4";
    /// <summary>uploads/{id}/video.mp4 in R2.</summary>
    public string VideoKey { get; set; } = "";
    /// <summary>False until the file has arrived in R2 and could be read.</summary>
    public bool Ready { get; set; }
    public long Bytes { get; set; }
    public double DurationSeconds { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>A JPEG in R2 (null = the channels pick a frame).</summary>
    public string? ThumbnailKey { get; set; }

    public bool ToYouTube { get; set; } = true;
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> Tags { get; set; } = [];
    public string? PlaylistId { get; set; }
    public string? PlaylistTitle { get; set; }
    /// <summary>YouTube's category number: 24 Entertainment, 27 Education, 28 Science &amp; Technology…</summary>
    public string CategoryId { get; set; } = "28";
    public bool MadeForKids { get; set; }
    /// <summary>private, unlisted or public.</summary>
    public string Privacy { get; set; } = "public";
    /// <summary>YouTube's "altered or synthetic content" and Instagram's AI info label. Null = the owner hasn't said yet.</summary>
    public bool? AiContent { get; set; }

    public bool ToInstagram { get; set; }
    public string Caption { get; set; } = "";
    public bool ShareToFeed { get; set; } = true;

    /// <summary>The comment the owner pins once the video can be watched.</summary>
    public string PinnedComment { get; set; } = "";

    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? ApprovedBy { get; set; }
}
