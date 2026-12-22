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
    public DbSet<Source> Sources => Set<Source>();
    public DbSet<NewsItem> NewsItems => Set<NewsItem>();
    public DbSet<Shift> Shifts => Set<Shift>();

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
            e.Property(p => p.BannedTopics).HasColumnType("text[]");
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

        // Day 3: the news radar.
        b.Entity<Source>(e =>
        {
            e.ToTable("sources");
            e.HasKey(s => s.Id);
            e.Property(s => s.Name).HasMaxLength(120);
            e.Property(s => s.Url).HasMaxLength(1000);
            e.Property(s => s.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.Category).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.LastStatus).HasMaxLength(20);
            e.Property(s => s.LastError).HasMaxLength(500);
            e.HasIndex(s => new { s.WorkspaceId, s.Name }).IsUnique();
            e.HasOne<Workspace>().WithMany().HasForeignKey(s => s.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Shift>(e =>
        {
            e.ToTable("shifts");
            e.HasKey(s => s.Id);
            e.Property(s => s.StartedBy).HasMaxLength(64);
            e.Property(s => s.Trigger).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.Details).HasColumnType("jsonb");
            e.HasIndex(s => new { s.WorkspaceId, s.StartedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(s => s.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<NewsItem>(e =>
        {
            e.ToTable("news_items");
            e.HasKey(n => n.Id);
            e.Property(n => n.Title).HasMaxLength(400);
            e.Property(n => n.Summary).HasMaxLength(1000);
            e.Property(n => n.Url).HasMaxLength(1000);
            e.Property(n => n.CanonicalUrl).HasMaxLength(1000);
            e.Property(n => n.TitleKey).HasMaxLength(400);
            e.Property(n => n.SourceNames).HasColumnType("text[]");
            e.Property(n => n.Origin).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(n => new { n.WorkspaceId, n.CanonicalUrl }).IsUnique();
            e.HasIndex(n => new { n.WorkspaceId, n.PublishedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(n => n.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Shift>().WithMany().HasForeignKey(n => n.ShiftId).OnDelete(DeleteBehavior.Cascade);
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
