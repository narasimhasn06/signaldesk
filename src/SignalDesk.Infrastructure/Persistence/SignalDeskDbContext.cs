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
    public DbSet<Topic> Topics => Set<Topic>();
    public DbSet<TopicSource> TopicSources => Set<TopicSource>();
    public DbSet<TopicPage> TopicPages => Set<TopicPage>();
    public DbSet<TopicSettings> TopicSettings => Set<TopicSettings>();
    public DbSet<ContentPack> ContentPacks => Set<ContentPack>();
    public DbSet<Draft> Drafts => Set<Draft>();
    public DbSet<ContentClaim> Claims => Set<ContentClaim>();
    public DbSet<ChannelConnection> ChannelConnections => Set<ChannelConnection>();
    public DbSet<Publication> Publications => Set<Publication>();
    public DbSet<Upload> Uploads => Set<Upload>();
    public DbSet<ScheduledPost> ScheduledPosts => Set<ScheduledPost>();
    public DbSet<ContentSettings> ContentSettings => Set<ContentSettings>();
    public DbSet<DataProtectionKeyRow> DataProtectionKeys => Set<DataProtectionKeyRow>();
    public DbSet<Render> Renders => Set<Render>();
    public DbSet<MediaAsset> MediaAssets => Set<MediaAsset>();
    public DbSet<CostEntry> CostEntries => Set<CostEntry>();
    public DbSet<Composition> Compositions => Set<Composition>();
    public DbSet<EchoSettings> EchoSettings => Set<EchoSettings>();
    public DbSet<WorkEntry> WorkEntries => Set<WorkEntry>();
    public DbSet<EchoReport> EchoReports => Set<EchoReport>();
    public DbSet<MetricReading> MetricReadings => Set<MetricReading>();
    public DbSet<FollowerReading> FollowerReadings => Set<FollowerReading>();
    public DbSet<MetricsState> MetricsStates => Set<MetricsState>();
    public DbSet<ProviderCall> ProviderCalls => Set<ProviderCall>();
    public DbSet<WeightReview> WeightReviews => Set<WeightReview>();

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
            e.Property(w => w.NewsShift).HasDefaultValue(true).HasSentinel(true);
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
            // Day 6: presenter settings. Defaults so existing rows get values when the columns are added.
            e.Property(p => p.VoiceId).HasMaxLength(80).HasDefaultValue("");
            e.Property(p => p.AvatarEngine).HasConversion<string>().HasMaxLength(20).HasDefaultValue(AvatarEngine.VoiceOnly);
            e.Property(p => p.BaseClips).HasColumnType("text[]").HasDefaultValueSql("'{}'::text[]");
            e.Property(p => p.Pronunciations).HasColumnType("text[]").HasDefaultValueSql("'{}'::text[]");
            // Day 7: the finished Short.
            e.Property(p => p.ShortLanguage).HasMaxLength(5).HasDefaultValue("en");
            e.Property(p => p.AccentColor).HasMaxLength(7).HasDefaultValue("");
            e.Property(p => p.EndTitle).HasMaxLength(60).HasDefaultValue("");
            e.Property(p => p.EndSubtitle).HasMaxLength(80).HasDefaultValue("");
            e.Property(p => p.YouTubeHandle).HasMaxLength(60).HasDefaultValue("");
            e.Property(p => p.InstagramHandle).HasMaxLength(60).HasDefaultValue("");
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
            e.Property(n => n.AlsoUrls).HasColumnType("text[]").HasDefaultValueSql("'{}'::text[]");
            e.Property(n => n.Origin).HasConversion<string>().HasMaxLength(20);
            e.Property(n => n.Embedding).HasColumnType("real[]");
            e.HasIndex(n => new { n.WorkspaceId, n.CanonicalUrl }).IsUnique();
            e.HasIndex(n => new { n.WorkspaceId, n.PublishedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(n => n.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Shift>().WithMany().HasForeignKey(n => n.ShiftId).OnDelete(DeleteBehavior.Cascade);
        });

        // Day 4: topics.
        b.Entity<Topic>(e =>
        {
            e.ToTable("topics");
            e.HasKey(t => t.Id);
            e.Property(t => t.Title).HasMaxLength(200);
            e.Property(t => t.WhatHappened).HasMaxLength(600);
            e.Property(t => t.WhyItMatters).HasMaxLength(400);
            e.Property(t => t.Angle).HasMaxLength(300);
            e.Property(t => t.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(t => t.Breakdown).HasColumnType("jsonb");
            e.Property(t => t.TrustBreakdown).HasColumnType("jsonb");
            e.Property(t => t.FactSheet).HasColumnType("jsonb");
            e.Property(t => t.Links).HasColumnType("text[]");
            e.Property(t => t.SourceNames).HasColumnType("text[]");
            e.Property(t => t.Embedding).HasColumnType("real[]");
            e.Property(t => t.DecidedBy).HasMaxLength(64);
            e.Property(t => t.DecidedVia).HasMaxLength(20);
            e.HasIndex(t => new { t.WorkspaceId, t.BuiltAt });
            e.HasIndex(t => t.ShiftId);
            e.HasOne<Workspace>().WithMany().HasForeignKey(t => t.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Shift>().WithMany().HasForeignKey(t => t.ShiftId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TopicSource>(e =>
        {
            e.ToTable("topic_sources");
            e.HasKey(s => new { s.TopicId, s.NewsItemId });
            e.HasOne<Topic>().WithMany(t => t.Sources).HasForeignKey(s => s.TopicId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(s => s.NewsItem).WithMany().HasForeignKey(s => s.NewsItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(s => s.NewsItemId);
        });

        b.Entity<TopicPage>(e =>
        {
            e.ToTable("topic_pages");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Url).HasMaxLength(2000);
            e.HasIndex(p => p.TopicId);
            e.HasOne<Topic>().WithMany(t => t.Pages).HasForeignKey(p => p.TopicId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TopicSettings>(e =>
        {
            e.ToTable("topic_settings");
            e.HasKey(s => s.WorkspaceId);
            e.Property(s => s.FocusKeywords).HasColumnType("text[]");
            e.Property(s => s.LearnWeights).HasDefaultValue(true).ValueGeneratedNever();
            e.Property(s => s.OwnerWeights).HasColumnType("integer[]");
            e.Property(s => s.BlockedSites).HasColumnType("text[]").HasDefaultValueSql("'{}'");
            e.Property(s => s.AllowedSites).HasColumnType("text[]").HasDefaultValueSql("'{}'");
            e.HasOne<Workspace>().WithOne().HasForeignKey<TopicSettings>(s => s.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        // Day 5: content packs, claims, channel connections and publications.
        b.Entity<ContentPack>(e =>
        {
            e.ToTable("content_packs");
            e.HasKey(p => p.Id);
            e.HasIndex(p => p.TopicId).IsUnique();
            e.HasIndex(p => new { p.WorkspaceId, p.CreatedAt });
            e.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(p => p.WrittenBy).HasMaxLength(80);
            e.Property(p => p.CheckedBy).HasMaxLength(40);
            e.Property(p => p.Notes).HasColumnType("text[]");
            e.Property(p => p.ApprovedBy).HasMaxLength(64);
            e.Property(p => p.ApprovedVia).HasMaxLength(20);
            e.Property(p => p.StatusReason).HasMaxLength(600);
            e.HasOne<Workspace>().WithMany().HasForeignKey(p => p.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Topic>().WithMany().HasForeignKey(p => p.TopicId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Draft>(e =>
        {
            e.ToTable("drafts");
            e.HasKey(d => d.Id);
            e.Property(d => d.Id).ValueGeneratedNever();
            e.Property(d => d.Channel).HasConversion<string>().HasMaxLength(20);
            e.Property(d => d.Title).HasMaxLength(200);
            e.Property(d => d.Body).HasMaxLength(6000);
            e.Property(d => d.Comment).HasMaxLength(1500);
            e.Property(d => d.Tags).HasColumnType("text[]");
            e.Property(d => d.Lines).HasColumnType("text[]");
            e.Property(d => d.CreatedBy).HasMaxLength(64);
            e.Property(d => d.Origin).HasMaxLength(20);
            e.HasIndex(d => new { d.PackId, d.Channel, d.Version }).IsUnique();
            e.HasOne<ContentPack>().WithMany(p => p.Drafts).HasForeignKey(d => d.PackId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ContentClaim>(e =>
        {
            e.ToTable("claims");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever();
            e.Property(c => c.Channel).HasConversion<string>().HasMaxLength(20);
            e.Property(c => c.Verdict).HasConversion<string>().HasMaxLength(20);
            e.Property(c => c.Text).HasMaxLength(500);
            e.Property(c => c.SourceUrl).HasMaxLength(1000);
            e.Property(c => c.Reason).HasMaxLength(300);
            e.Property(c => c.CheckedBy).HasMaxLength(20);
            e.HasIndex(c => c.PackId);
            e.HasOne<ContentPack>().WithMany(p => p.Claims).HasForeignKey(c => c.PackId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ChannelConnection>(e =>
        {
            e.ToTable("channel_connections");
            e.HasKey(c => c.Id);
            e.HasIndex(c => new { c.WorkspaceId, c.Channel }).IsUnique();
            e.Property(c => c.Channel).HasMaxLength(20);
            e.Property(c => c.AccountId).HasMaxLength(200);
            e.Property(c => c.AccountName).HasMaxLength(200);
            e.Property(c => c.Scopes).HasMaxLength(300);
            e.Property(c => c.ConnectedBy).HasMaxLength(64);
            e.HasOne<Workspace>().WithMany().HasForeignKey(c => c.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Publication>(e =>
        {
            e.ToTable("publications");
            e.HasKey(p => p.Id);
            e.Property(p => p.Channel).HasConversion<string>().HasMaxLength(20);
            e.Property(p => p.ExternalId).HasMaxLength(200);
            e.Property(p => p.Url).HasMaxLength(500);
            e.Property(p => p.CommentId).HasMaxLength(200);
            e.Property(p => p.Error).HasMaxLength(600);
            e.Property(p => p.CreatedBy).HasMaxLength(64);
            e.Property(p => p.Privacy).HasMaxLength(20);
            e.Property(p => p.PlaylistId).HasMaxLength(64);
            e.HasIndex(p => p.PackId);
            e.HasIndex(p => new { p.WorkspaceId, p.CreatedAt });
            e.HasIndex(p => p.UploadId);
            e.HasOne<ContentPack>().WithMany().HasForeignKey(p => p.PackId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Upload>().WithMany().HasForeignKey(p => p.UploadId).OnDelete(DeleteBehavior.Cascade);
        });

        // Day 13: the owner's own videos.
        b.Entity<Upload>(e =>
        {
            e.ToTable("uploads");
            e.HasKey(u => u.Id);
            e.Property(u => u.FileName).HasMaxLength(200);
            e.Property(u => u.ContentType).HasMaxLength(40);
            e.Property(u => u.VideoKey).HasMaxLength(200);
            e.Property(u => u.ThumbnailKey).HasMaxLength(200);
            e.Property(u => u.Title).HasMaxLength(200);
            e.Property(u => u.PlaylistId).HasMaxLength(64);
            e.Property(u => u.PlaylistTitle).HasMaxLength(200);
            e.Property(u => u.CategoryId).HasMaxLength(4);
            e.Property(u => u.Privacy).HasMaxLength(20);
            e.Property(u => u.PinnedComment).HasMaxLength(600);
            e.Property(u => u.CreatedBy).HasMaxLength(64);
            e.Property(u => u.ApprovedBy).HasMaxLength(64);
            e.HasIndex(u => new { u.WorkspaceId, u.CreatedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(u => u.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ScheduledPost>(e =>
        {
            e.ToTable("scheduled_posts");
            e.HasKey(s => s.Id);
            e.Property(s => s.Channel).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.Privacy).HasMaxLength(20);
            e.Property(s => s.Note).HasMaxLength(600);
            e.Property(s => s.CreatedBy).HasMaxLength(64);
            e.HasIndex(s => new { s.Status, s.DueAt });
            e.HasIndex(s => new { s.WorkspaceId, s.DueAt });
            e.HasIndex(s => s.PackId);
            // One open schedule per video and channel, whatever is clicked twice.
            e.HasIndex(s => new { s.UploadId, s.Channel }).IsUnique().HasFilter("upload_id IS NOT NULL AND status IN ('Scheduled', 'Publishing')");
            e.HasOne<ContentPack>().WithMany().HasForeignKey(s => s.PackId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Upload>().WithMany().HasForeignKey(s => s.UploadId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ContentSettings>(e =>
        {
            e.ToTable("content_settings");
            e.HasKey(s => s.WorkspaceId);
            e.Property(s => s.LinkPlacement).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.YouTubePlaylistId).HasMaxLength(64);
            e.Property(s => s.YouTubePlaylistTitle).HasMaxLength(200);
            e.HasOne<Workspace>().WithOne().HasForeignKey<ContentSettings>(s => s.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DataProtectionKeyRow>(e =>
        {
            e.ToTable("data_protection_keys");
            e.HasKey(k => k.Id);
        });

        // Day 6: renders, their files in R2, and what they cost.
        b.Entity<Render>(e =>
        {
            e.ToTable("renders");
            e.HasKey(r => r.Id);
            e.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(r => r.Engine).HasConversion<string>().HasMaxLength(20);
            e.Property(r => r.VoiceId).HasMaxLength(80);
            e.Property(r => r.BaseClip).HasMaxLength(200);
            e.Property(r => r.Step).HasMaxLength(100);
            e.Property(r => r.Error).HasMaxLength(600);
            e.Property(r => r.CreatedBy).HasMaxLength(64);
            e.HasIndex(r => new { r.PackId, r.CreatedAt });
            e.HasIndex(r => r.Status);
            e.HasOne<ContentPack>().WithMany().HasForeignKey(r => r.PackId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MediaAsset>(e =>
        {
            e.ToTable("media_assets");
            e.HasKey(a => a.Id);
            e.Property(a => a.Id).ValueGeneratedNever();
            e.Property(a => a.Part).HasMaxLength(20);
            e.Property(a => a.Kind).HasMaxLength(20);
            e.Property(a => a.Key).HasMaxLength(300);
            e.Property(a => a.Url).HasMaxLength(500);
            e.Property(a => a.ContentType).HasMaxLength(60);
            e.Property(a => a.ProviderJobId).HasMaxLength(100);
            e.HasIndex(a => a.RenderId);
            e.HasIndex(a => a.PackId);
            e.HasOne<Render>().WithMany(r => r.Assets).HasForeignKey(a => a.RenderId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<CostEntry>(e =>
        {
            e.ToTable("cost_entries");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever();
            e.Property(c => c.Provider).HasMaxLength(30);
            e.Property(c => c.Item).HasMaxLength(60);
            e.Property(c => c.Unit).HasMaxLength(20);
            e.Property(c => c.EstimatedUsd).HasPrecision(12, 4);
            e.HasIndex(c => new { c.WorkspaceId, c.CreatedAt });
            e.HasIndex(c => c.PackId);
            // No foreign key: a cost is written while its task is still running, the timesheet line when it ends.
            e.HasIndex(c => c.WorkEntryId);
            e.HasOne<Workspace>().WithMany().HasForeignKey(c => c.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        // Day 11: the employee layer.
        b.Entity<EchoSettings>(e =>
        {
            e.ToTable("echo_settings");
            e.HasKey(s => s.WorkspaceId);
            e.Property(s => s.StandupAt).HasMaxLength(5);
            e.Property(s => s.ReportEmail).HasMaxLength(200);
            e.Property(s => s.TopicsEmailEnabled).HasDefaultValue(true).HasSentinel(true);
            e.Property(s => s.AutoPostTopics).HasColumnType("text[]");
            e.HasOne<Workspace>().WithOne().HasForeignKey<EchoSettings>(s => s.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<WorkEntry>(e =>
        {
            e.ToTable("work_entries");
            e.HasKey(w => w.Id);
            e.Property(w => w.Id).ValueGeneratedNever();
            e.Property(w => w.Task).HasMaxLength(60);
            e.Property(w => w.Title).HasMaxLength(200);
            e.HasIndex(w => new { w.WorkspaceId, w.StartedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(w => w.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<EchoReport>(e =>
        {
            e.ToTable("echo_reports");
            e.HasKey(r => r.Id);
            e.Property(r => r.Kind).HasConversion<string>().HasMaxLength(10);
            e.Property(r => r.Error).HasMaxLength(300);
            e.HasIndex(r => new { r.WorkspaceId, r.Kind, r.Period }).IsUnique();
            e.HasOne<Workspace>().WithMany().HasForeignKey(r => r.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        // Day 12: metrics and learning.
        b.Entity<MetricReading>(e =>
        {
            e.ToTable("metric_readings");
            e.HasKey(m => m.Id);
            e.Property(m => m.By).HasMaxLength(64);
            e.HasIndex(m => new { m.PublicationId, m.ReadAt });
            e.HasIndex(m => new { m.WorkspaceId, m.ReadAt });
            e.HasOne<Publication>().WithMany().HasForeignKey(m => m.PublicationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<FollowerReading>(e =>
        {
            e.ToTable("follower_readings");
            e.HasKey(f => f.Id);
            e.Property(f => f.Channel).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(f => new { f.WorkspaceId, f.Channel, f.ReadAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(f => f.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MetricsState>(e =>
        {
            e.ToTable("metrics_state");
            e.HasKey(m => m.WorkspaceId);
            e.Property(m => m.Notes).HasColumnType("text[]");
            e.HasOne<Workspace>().WithOne().HasForeignKey<MetricsState>(m => m.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<WeightReview>(e =>
        {
            e.ToTable("weight_reviews");
            e.HasKey(r => r.Id);
            e.Property(r => r.Before).HasColumnType("integer[]");
            e.Property(r => r.After).HasColumnType("integer[]");
            e.Property(r => r.Reason).HasMaxLength(400);
            e.HasIndex(r => new { r.WorkspaceId, r.At });
            e.HasOne<Workspace>().WithMany().HasForeignKey(r => r.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ProviderCall>(e =>
        {
            e.ToTable("provider_calls");
            e.HasKey(c => c.Id);
            e.Property(c => c.Provider).HasMaxLength(20);
            e.Property(c => c.Method).HasMaxLength(10);
            e.Property(c => c.Target).HasMaxLength(200);
            e.Property(c => c.Error).HasMaxLength(300);
            e.Property(c => c.RequestId).HasMaxLength(64);
            e.HasIndex(c => c.At);
        });

        // Day 7: finished Shorts.
        b.Entity<Composition>(e =>
        {
            e.ToTable("compositions");
            e.HasKey(c => c.Id);
            e.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(c => c.Step).HasMaxLength(100);
            e.Property(c => c.Error).HasMaxLength(600);
            e.Property(c => c.Key).HasMaxLength(300);
            e.Property(c => c.Url).HasMaxLength(500);
            e.Property(c => c.ThumbnailUrl).HasMaxLength(500);
            e.Property(c => c.Music).HasMaxLength(200);
            e.Property(c => c.CreatedBy).HasMaxLength(64);
            e.HasIndex(c => new { c.PackId, c.CreatedAt });
            e.HasIndex(c => c.Status);
            e.HasOne<ContentPack>().WithMany().HasForeignKey(c => c.PackId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Render>().WithMany().HasForeignKey(c => c.RenderId).OnDelete(DeleteBehavior.Cascade);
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
