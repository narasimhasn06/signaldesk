using System.Text;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Core.Domain;

namespace SignalDesk.Infrastructure.Persistence;

public sealed class SignalDeskDbContext(DbContextOptions<SignalDeskDbContext> options) : DbContext(options)
{
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<WorkspaceMember> WorkspaceMembers => Set<WorkspaceMember>();
    public DbSet<BrandProfile> BrandProfiles => Set<BrandProfile>();
    public DbSet<ActivityLogEntry> ActivityLog => Set<ActivityLogEntry>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Workspace>(e =>
        {
            e.ToTable("workspaces");
            e.HasKey(w => w.Id);
            e.HasIndex(w => w.Slug).IsUnique();
            e.Property(w => w.Slug).HasMaxLength(60);
            e.Property(w => w.Name).HasMaxLength(120);
            e.Property(w => w.Timezone).HasMaxLength(60);
            e.Property(w => w.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(w => w.PermissionLevel).HasConversion<string>().HasMaxLength(4);
            e.HasOne(w => w.BrandProfile).WithOne(p => p.Workspace)
                .HasForeignKey<BrandProfile>(p => p.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AppUser>(e =>
        {
            e.ToTable("users");
            e.HasKey(u => u.Id);
            e.HasIndex(u => u.Email).IsUnique();
            e.Property(u => u.Email).HasMaxLength(254);
            e.Property(u => u.DisplayName).HasMaxLength(120);
        });

        b.Entity<WorkspaceMember>(e =>
        {
            e.ToTable("workspace_members");
            e.HasKey(m => new { m.WorkspaceId, m.UserId });
            e.Property(m => m.Role).HasConversion<string>().HasMaxLength(10);
            e.HasOne(m => m.Workspace).WithMany(w => w.Members).HasForeignKey(m => m.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(m => m.User).WithMany(u => u.Memberships).HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(m => m.UserId);
        });

        b.Entity<BrandProfile>(e =>
        {
            e.ToTable("brand_profiles");
            e.HasKey(p => p.WorkspaceId);
            e.Property(p => p.Voice).HasMaxLength(300);
            e.Property(p => p.Audience).HasMaxLength(300);
            e.Property(p => p.BannedWords).HasColumnType("text[]");
            e.Property(p => p.DefaultHashtags).HasColumnType("text[]");
            e.Property(p => p.Languages).HasColumnType("text[]");
        });

        b.Entity<ActivityLogEntry>(e =>
        {
            e.ToTable("activity_log");
            e.HasKey(a => a.Id);
            e.Property(a => a.Id).UseIdentityAlwaysColumn();
            e.Property(a => a.Actor).HasMaxLength(64);
            e.Property(a => a.Action).HasMaxLength(64);
            e.Property(a => a.Details).HasColumnType("jsonb");
            e.Property(a => a.RequestId).HasMaxLength(64);
            e.HasIndex(a => new { a.WorkspaceId, a.CreatedAt });
        });

        ApplySnakeCaseColumns(b);
    }

    /// <summary>Columns, keys and indexes in snake_case so the tables read naturally in psql and n8n.</summary>
    private static void ApplySnakeCaseColumns(ModelBuilder b)
    {
        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
                property.SetColumnName(SnakeCase.Convert(property.Name));
            foreach (var key in entity.GetKeys())
                key.SetName(SnakeCase.Convert(key.GetName() ?? ""));
            foreach (var fk in entity.GetForeignKeys())
                fk.SetConstraintName(SnakeCase.Convert(fk.GetConstraintName() ?? ""));
            foreach (var index in entity.GetIndexes())
                index.SetDatabaseName(SnakeCase.Convert(index.GetDatabaseName() ?? ""));
        }
    }
}

public static class SnakeCase
{
    /// <summary>"ToneFormal" → "tone_formal", "PK_brand_profiles" → "pk_brand_profiles".</summary>
    public static string Convert(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                var prev = i > 0 ? name[i - 1] : '_';
                var next = i + 1 < name.Length ? name[i + 1] : '_';
                var startsWord = i > 0 && prev != '_' && (char.IsLower(prev) || char.IsDigit(prev) || char.IsLower(next));
                if (startsWord) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
