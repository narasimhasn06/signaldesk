namespace SignalDesk.Core.Domain;

public sealed class Workspace
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Slug { get; set; }
    public required string Name { get; set; }
    public WorkspaceKind Kind { get; set; }
    public string Timezone { get; set; } = "Asia/Kolkata";
    public PermissionLevel PermissionLevel { get; set; } = PermissionLevel.L2;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Day 11: set while the owner has Echo paused here: no morning shift, and nothing is published.</summary>
    public DateTime? PausedAt { get; set; }

    /// <summary>Day 13: Echo reads the news here every morning. Off = only the owner's own videos (Uploads, Calendar, Metrics).</summary>
    public bool NewsShift { get; set; } = true;

    public BrandProfile? BrandProfile { get; set; }
    public List<WorkspaceMember> Members { get; set; } = [];
}
