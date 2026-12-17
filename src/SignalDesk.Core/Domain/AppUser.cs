namespace SignalDesk.Core.Domain;

public sealed class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Always stored lower-case.</summary>
    public required string Email { get; set; }
    public required string DisplayName { get; set; }
    public string PasswordHash { get; set; } = "";
    /// <summary>The public demo login; never a member of a real workspace.</summary>
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }

    public List<WorkspaceMember> Memberships { get; set; } = [];
}
