using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Radar;

namespace SignalDesk.Infrastructure.Seed;

/// <summary>
/// Creates the three workspaces, their brand profiles and the four users. Safe to run on every start:
/// existing workspaces and brand profiles are left as they are (so edits survive a restart); a user's
/// password is updated only when the seed password in .env no longer matches it.
/// </summary>
public sealed class DemoSeeder(SignalDeskDbContext db, IPasswordHasher<AppUser> hasher, IOptions<SeedOptions> options,
    ILogger<DemoSeeder> log, TimeProvider clock)
{
    public const string OwnerEmail = "owner@signaldesk.test";
    public const string EditorEmail = "editor@signaldesk.test";
    public const string ViewerEmail = "viewer@kodulabs.test";
    public const string DemoEmail = "demo@signaldesk.test";

    public const string Dhruvika = "dhruvika";
    public const string NarasimhaSn = "narasimha-sn";
    public const string KoduLabs = "kodu-labs";

    private sealed record WorkspaceSeed(string Slug, string Name, WorkspaceKind Kind, PermissionLevel Level, BrandProfile Profile);
    private sealed record UserSeed(string Email, string Name, bool IsDemo, string Password, (string Slug, Role Role)[] Memberships);

    public async Task RunAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var o = options.Value;

        foreach (var w in Workspaces())
        {
            if (await db.Workspaces.AnyAsync(x => x.Slug == w.Slug, ct)) continue;
            var workspace = new Workspace { Slug = w.Slug, Name = w.Name, Kind = w.Kind, PermissionLevel = w.Level, CreatedAt = now };
            w.Profile.UpdatedAt = now;
            workspace.BrandProfile = w.Profile;
            db.Workspaces.Add(workspace);
            log.LogInformation("Seeded workspace {Slug}", w.Slug);
        }
        await db.SaveChangesAsync(ct);

        // Only the seeded ones: a workspace the owner added (Day 13) gets no news sources, voice or colours from here.
        var seeded = Workspaces().Select(w => w.Slug).ToList();
        var bySlug = await db.Workspaces.Where(w => seeded.Contains(w.Slug)).ToDictionaryAsync(w => w.Slug, w => w.Id, ct);

        // Day 3: a workspace without any news source gets the default list (an owner's edits are left alone).
        foreach (var workspaceId in bySlug.Values)
        {
            if (await db.Sources.AnyAsync(s => s.WorkspaceId == workspaceId, ct)) continue;
            db.Sources.AddRange(SourceCatalog.For(workspaceId, now));
            log.LogInformation("Seeded news sources for workspace {WorkspaceId}", workspaceId);
        }
        // Day 4: topic scoring settings; only the real workspace sends cards to Telegram.
        foreach (var (slug, workspaceId) in bySlug)
        {
            if (await db.TopicSettings.AnyAsync(s => s.WorkspaceId == workspaceId, ct)) continue;
            db.TopicSettings.Add(new TopicSettings
            {
                WorkspaceId = workspaceId,
                UpdatedAt = now,
                SendToTelegram = slug == NarasimhaSn,
                FocusKeywords = slug switch
                {
                    NarasimhaSn => ["n8n", "automation", "agents", "agent", "workflow", "api", ".net", "llm", "open source", "developer"],
                    Dhruvika => ["small business", "smb", "customers", "sales", "marketing", "productivity", "pricing", "whatsapp"],
                    _ => ["developer", "coding", "code", "open source", "sdk", "api", "github", "model", "benchmark"],
                },
            });
        }
        await db.SaveChangesAsync(ct);

        // Day 6: presenter voice and clips, for profiles that have none yet (an owner's own choice is left alone).
        foreach (var (slug, workspaceId) in bySlug)
        {
            var profile = await db.BrandProfiles.SingleOrDefaultAsync(p => p.WorkspaceId == workspaceId, ct);
            if (profile is null || profile.VoiceId.Length > 0) continue;
            (profile.VoiceId, profile.AvatarEngine, profile.BaseClips) = slug switch
            {
                // The cloned voice "Narasimha (SignalDesk) v3" and the blue-shirt base clips recorded on Day 2.
                NarasimhaSn => ("99S8Az8ZETlmuUpFeDdW", AvatarEngine.Lipsync, new List<string> { "base-01.mp4", "base-02.mp4", "base-03.mp4" }),
                // Library voices; fictional workspaces have no recorded presenter, so voice only.
                Dhruvika => ("3gsg3cxXyFLcGIfNbM6C", AvatarEngine.VoiceOnly, new List<string>()),
                _ => ("CN3wrf4wja2qO5yPhs0E", AvatarEngine.VoiceOnly, new List<string>()),
            };
            if (profile.Pronunciations.Count == 0) profile.Pronunciations = [.. MediaRules.DefaultPronunciations];
            log.LogInformation("Seeded presenter settings for {Slug}", slug);
        }
        await db.SaveChangesAsync(ct);

        // Day 7: the subscribe end screen. Only the real workspace shows real channel handles.
        foreach (var (slug, workspaceId) in bySlug)
        {
            var profile = await db.BrandProfiles.SingleOrDefaultAsync(p => p.WorkspaceId == workspaceId, ct);
            if (profile is null || profile.EndTitle.Length > 0) continue;
            (profile.EndTitle, profile.EndSubtitle, profile.YouTubeHandle, profile.InstagramHandle) = slug switch
            {
                NarasimhaSn => ("Daily AI signals", "for developers & builders", "@narasimha-automation", "@narasimha.automation"),
                Dhruvika => ("AI for your business", "one short update a day", "", ""),
                _ => ("AI news for builders", "in Hindi and Kannada", "", ""),
            };
        }
        await db.SaveChangesAsync(ct);

        // Day 7: each workspace's Short colour, and Kodu Labs' Shorts in Hindi (its voice is a Hindi voice).
        foreach (var (slug, workspaceId) in bySlug)
        {
            var profile = await db.BrandProfiles.SingleOrDefaultAsync(p => p.WorkspaceId == workspaceId, ct);
            if (profile is null || profile.AccentColor.Length > 0) continue;
            (profile.AccentColor, profile.ShortLanguage) = slug switch
            {
                NarasimhaSn => ("#0F766E", "en"),
                Dhruvika => ("#7C3AED", "en"),
                _ => ("#EA580C", "hi"),
            };
        }
        await db.SaveChangesAsync(ct);
        UserSeed[] users =
        [
            new(OwnerEmail, "Narasimha Murthy SN", false, o.OwnerPassword,
                [(Dhruvika, Role.Owner), (NarasimhaSn, Role.Owner), (KoduLabs, Role.Owner)]),
            new(EditorEmail, "Riya (Editor)", false, o.EditorPassword, [(Dhruvika, Role.Editor)]),
            new(ViewerEmail, "Kiran (Viewer)", false, o.ViewerPassword, [(KoduLabs, Role.Viewer)]),
            // The public demo login: fictional workspaces only, never the real one.
            new(DemoEmail, "Demo Viewer", true, o.DemoPassword, [(Dhruvika, Role.Viewer), (KoduLabs, Role.Viewer)]),
        ];

        foreach (var u in users)
        {
            if (string.IsNullOrWhiteSpace(u.Password))
            {
                log.LogWarning("No seed password set for {Email}; user skipped. Set it in .env.", u.Email);
                continue;
            }

            var user = await db.Users.Include(x => x.Memberships).SingleOrDefaultAsync(x => x.Email == u.Email, ct);
            if (user is null)
            {
                user = new AppUser { Email = u.Email, DisplayName = u.Name, IsDemo = u.IsDemo, CreatedAt = now };
                user.PasswordHash = hasher.HashPassword(user, u.Password);
                db.Users.Add(user);
                log.LogInformation("Seeded user {Email}", u.Email);
            }
            else if (hasher.VerifyHashedPassword(user, user.PasswordHash, u.Password) == PasswordVerificationResult.Failed)
            {
                user.PasswordHash = hasher.HashPassword(user, u.Password);
                log.LogInformation("Seed password changed for {Email}; hash updated", u.Email);
            }

            foreach (var (slug, role) in u.Memberships)
            {
                var workspaceId = bySlug[slug];
                if (user.Memberships.Any(m => m.WorkspaceId == workspaceId)) continue;
                user.Memberships.Add(new WorkspaceMember { WorkspaceId = workspaceId, UserId = user.Id, Role = role, CreatedAt = now });
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private static WorkspaceSeed[] Workspaces() =>
    [
        new(Dhruvika, "Dhruvika AI Advisory", WorkspaceKind.Fictional, PermissionLevel.L2, new BrandProfile
        {
            Voice = "Clear, practical, slightly opinionated. Explains what changed and what a small business should do about it.",
            Audience = "SMB founders in India adopting AI",
            ToneFormal = 40, ToneTechnical = 50, ToneOpinion = 65,
            BannedWords = ["revolutionary", "game-changer", "unleash"],
            DefaultHashtags = ["#AI", "#AIforBusiness", "#SMB"],
            Languages = ["en"],
        }),
        new(NarasimhaSn, "Narasimha SN", WorkspaceKind.Real, PermissionLevel.L2, new BrandProfile
        {
            Voice = "Hands-on builder explaining what changed in AI and how to use it in real automations.",
            Audience = "Founders and developers automating with AI",
            ToneFormal = 35, ToneTechnical = 75, ToneOpinion = 55,
            BannedWords = ["revolutionary", "mind-blowing"],
            DefaultHashtags = ["#AIAutomation", "#n8n", "#dotnet"],
            Languages = ["en"],
        }),
        new(KoduLabs, "Kodu Labs", WorkspaceKind.Fictional, PermissionLevel.L1, new BrandProfile
        {
            Voice = "Developer-to-developer, code first, no hype.",
            Audience = "Indian developers building with AI tools",
            ToneFormal = 20, ToneTechnical = 90, ToneOpinion = 50,
            BannedWords = ["synergy"],
            DefaultHashtags = ["#DevTools", "#AIcoding"],
            Languages = ["en", "kn", "hi"],
        }),
    ];
}
