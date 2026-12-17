namespace SignalDesk.Core.Domain;

/// <summary>A person's role inside one workspace.</summary>
public enum Role
{
    Viewer = 0,
    Editor = 1,
    Owner = 2,
}

/// <summary>How much Echo may do on its own in a workspace.</summary>
public enum PermissionLevel
{
    /// <summary>Drafts only, never publishes.</summary>
    L1 = 1,
    /// <summary>Publishes only after the owner approves (demo default).</summary>
    L2 = 2,
    /// <summary>Auto-posts low-risk content; everything else falls back to L2.</summary>
    L3 = 3,
}

public enum WorkspaceKind
{
    Fictional = 0,
    Real = 1,
}
