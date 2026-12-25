namespace SignalDesk.Core.Domain;

// Day 6: the avatar studio. A pack's Short script becomes the presenter's voice (ElevenLabs text to speech, the cloned
// voice for the real workspace) and, for workspaces with a recorded presenter, lip-synced face clips for the hook and
// the close (Eleven Lipsync re-mouths a trimmed base clip). The middle part is voice only: Day 7 lays it over visuals.

/// <summary>How a workspace's presenter appears in its Shorts.</summary>
public enum AvatarEngine
{
    /// <summary>Voice only: no face (fictional workspaces, or to save credits).</summary>
    VoiceOnly = 0,
    /// <summary>Recorded base clips re-mouthed by Eleven Lipsync for the hook and the close.</summary>
    Lipsync = 1,
}

public enum RenderStatus
{
    Queued = 0,
    Rendering = 1,
    Ready = 2,
    Failed = 3,
}

/// <summary>One render of a pack's script: voice for every part, face clips when the workspace has a presenter.</summary>
public sealed class Render
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid PackId { get; set; }
    /// <summary>The script draft version that was rendered.</summary>
    public Guid DraftId { get; set; }
    public int DraftVersion { get; set; }
    public RenderStatus Status { get; set; } = RenderStatus.Queued;
    public AvatarEngine Engine { get; set; }
    public string VoiceId { get; set; } = "";
    /// <summary>The base clip the face parts were cut from (Lipsync only).</summary>
    public string? BaseClip { get; set; }
    /// <summary>What the worker is doing now ("voice: hook", "lip sync: close"…), for the status chip.</summary>
    public string Step { get; set; } = "";
    public string? Error { get; set; }
    /// <summary>Credits the ElevenLabs account went down by during the render (measured), when it could be read.</summary>
    public long? MeasuredCredits { get; set; }
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    public List<MediaAsset> Assets { get; set; } = [];
}

/// <summary>A file a render produced, stored in R2 (raw/{packId}/{renderId}/...).</summary>
public sealed class MediaAsset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RenderId { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid PackId { get; set; }
    /// <summary>"hook", "body" or "close".</summary>
    public string Part { get; set; } = "";
    /// <summary>"voice" (mp3), "timing" (word timings, json) or "face" (lip-synced mp4).</summary>
    public string Kind { get; set; } = "";
    public string Key { get; set; } = "";
    public string Url { get; set; } = "";
    public string ContentType { get; set; } = "";
    public double DurationSeconds { get; set; }
    public long Bytes { get; set; }
    /// <summary>The ElevenLabs lip-sync job id, for support questions.</summary>
    public string? ProviderJobId { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>What a render cost: one row per provider call, in credits and an estimate in US dollars.</summary>
public sealed class CostEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid? PackId { get; set; }
    public Guid? RenderId { get; set; }
    /// <summary>Day 11: the timesheet line this belongs to (null for costs from before the timesheet).</summary>
    public Guid? WorkEntryId { get; set; }
    /// <summary>"elevenlabs" or "gemini".</summary>
    public string Provider { get; set; } = "";
    /// <summary>"tts: hook", "lipsync: close"….</summary>
    public string Item { get; set; } = "";
    public double Units { get; set; }
    /// <summary>"characters", "seconds", "tokens" or "searches".</summary>
    public string Unit { get; set; } = "";
    public long Credits { get; set; }
    public decimal EstimatedUsd { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// Day 7: one finished Short made from a ready render: intro card, the hook (face or card), headline cards over the
/// body voice, the close, an end card, word-timed captions, a music bed, loudness at -14 LUFS. Re-composing makes a
/// new one from the same render without new ElevenLabs charges.
/// </summary>
public sealed class Composition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid PackId { get; set; }
    public Guid RenderId { get; set; }
    public RenderStatus Status { get; set; } = RenderStatus.Queued;
    public string Step { get; set; } = "";
    public string? Error { get; set; }
    /// <summary>final/{pack}/{composition}/short.mp4 in R2, and its public URL.</summary>
    public string? Key { get; set; }
    public string? Url { get; set; }
    public string? ThumbnailUrl { get; set; }
    public double DurationSeconds { get; set; }
    public long Bytes { get; set; }
    /// <summary>The music file laid under the voice, or null for none.</summary>
    public string? Music { get; set; }
    /// <summary>The script version whose headlines were drawn on the cards.</summary>
    public int DraftVersion { get; set; }
    /// <summary>How long ffmpeg took for the final video.</summary>
    public double? EncodeSeconds { get; set; }
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}
