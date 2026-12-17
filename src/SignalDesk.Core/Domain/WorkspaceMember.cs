namespace SignalDesk.Core.Domain;

/// <summary>One row per user per workspace, so one sign-in can switch between workspaces.</summary>
public sealed class WorkspaceMember
{
    public Guid WorkspaceId { get; set; }
    public Workspace? Workspace { get; set; }
    public Guid UserId { get; set; }
    public AppUser? User { get; set; }
    public Role Role { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
