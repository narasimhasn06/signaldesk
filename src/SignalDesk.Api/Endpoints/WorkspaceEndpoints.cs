using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Brand;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Email;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Providers;
using SignalDesk.Infrastructure.Workspaces;

namespace SignalDesk.Api.Endpoints;

public sealed record WorkspaceDto(Guid Id, string Slug, string Name, string Kind, string Role, string PermissionLevel, string Timezone,
    bool NewsShift, string AccentColor, string Language);
public sealed record MeDto(Guid Id, string Email, string Name, bool IsDemo, IReadOnlyList<WorkspaceDto> Workspaces, bool CanAddWorkspace);
public sealed record BrandProfileDto(
    string Voice, string Audience, int ToneFormal, int ToneTechnical, int ToneOpinion,
    IReadOnlyList<string> BannedWords, IReadOnlyList<string> DefaultHashtags, IReadOnlyList<string> Languages,
    DateTime UpdatedAt, bool CanEdit, IReadOnlyList<string> BannedTopics);
public sealed record ActivityDto(long Id, string Actor, string Action, string Details, string? RequestId, DateTime CreatedAt, string? Text);

public static class WorkspaceEndpoints
{
    private const int PageSize = 50;

    private static bool CanSeeServices(WorkspaceMembership m) => RoleRules.CanSeeActivity(m.Role) && m.Workspace.Kind == WorkspaceKind.Real;

    /// <summary>A search word as a LIKE pattern, with its own % and _ taken literally.</summary>
    private static string? Like(string? q) => string.IsNullOrWhiteSpace(q) ? null
        : "%" + q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public static void MapWorkspaceEndpoints(this WebApplication app)
    {
        app.MapGet("/api/me", async (ClaimsPrincipal principal, SignalDeskDbContext db, WorkspaceService workspaces, CancellationToken ct) =>
        {
            var userId = principal.UserId();
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId);
            if (user is null) return Results.Unauthorized();
            return Results.Ok(new MeDto(user.Id, user.Email, user.DisplayName, user.IsDemo, await MyWorkspaces(db, userId), await workspaces.MayAddAsync(userId, ct)));
        });

        // Day 13: one workspace per channel brand.
        app.MapPost("/api/workspaces", async (WorkspaceInput input, ClaimsPrincipal principal, WorkspaceService workspaces, HttpContext http, CancellationToken ct) =>
        {
            var userId = principal.UserId();
            if (!await workspaces.MayAddAsync(userId, ct)) return WorkspaceAccess.Forbidden("Only the owner of a real workspace can add workspaces.");
            var r = await workspaces.AddAsync(userId, input, http.TraceIdentifier, ct);
            return r.Errors.Count > 0 ? Results.ValidationProblem(r.Errors, "Please fix the items below.")
                : r.Refused is { } no ? Results.Problem(no, statusCode: StatusCodes.Status409Conflict) : Results.Ok(new { r.Workspace!.Slug });
        }).RequireAuthorization();

        app.MapGet("/api/workspaces", async (ClaimsPrincipal principal, SignalDeskDbContext db) =>
            Results.Ok(await MyWorkspaces(db, principal.UserId())));

        var ws = app.MapGroup("/api/workspaces/{slug}");

        ws.MapPut("", async (string slug, WorkspaceInput input, ClaimsPrincipal principal, SignalDeskDbContext db, WorkspaceService workspaces, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (access.Role != Role.Owner) return WorkspaceAccess.Forbidden("Only the workspace owner can change it.");
            var r = await workspaces.ChangeAsync(access.Workspace, input, principal.UserId().ToString(), http.TraceIdentifier, ct);
            return r.Errors.Count > 0 ? Results.ValidationProblem(r.Errors, "Please fix the items below.") : Results.Ok(new { slug });
        });

        ws.MapGet("/brand-profile", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug);
            if (access is null) return WorkspaceAccess.NotFound();
            var profile = await db.BrandProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.WorkspaceId == access.Workspace.Id)
                          ?? new BrandProfile { WorkspaceId = access.Workspace.Id };
            return Results.Ok(ToDto(profile, RoleRules.CanEditBrand(access.Role)));
        });

        ws.MapPut("/brand-profile", async (string slug, BrandProfileInput input, ClaimsPrincipal principal,
            SignalDeskDbContext db, IActivityLogger activity, HttpContext http, TimeProvider clock) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditBrand(access.Role))
                return WorkspaceAccess.Forbidden("Only the workspace owner or an editor can change the brand profile.");

            var clean = BrandProfileRules.Normalize(input);
            var errors = BrandProfileRules.Validate(clean);
            if (errors.Count > 0) return Results.ValidationProblem(errors, "Please fix the items below.");

            var profile = await db.BrandProfiles.SingleOrDefaultAsync(p => p.WorkspaceId == access.Workspace.Id);
            if (profile is null)
            {
                profile = new BrandProfile { WorkspaceId = access.Workspace.Id };
                db.BrandProfiles.Add(profile);
            }
            BrandProfileRules.Apply(profile, clean, principal.UserId(), clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.BrandProfileSaved,
                new { clean.ToneFormal, clean.ToneTechnical, clean.ToneOpinion, bannedWords = clean.BannedWords!.Count,
                      hashtags = clean.DefaultHashtags!.Count, languages = clean.Languages,
                      bannedTopics = clean.BannedTopics?.Count }, http.TraceIdentifier);
            return Results.Ok(ToDto(profile, canEdit: true));
        });

        // Day 12: who did what, newest first, with filters. before = the last id of the page before.
        ws.MapGet("/activity", async (string slug, string? who, string? q, long? before, ClaimsPrincipal principal, SignalDeskDbContext db, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanSeeActivity(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can see the activity log.");

            // This workspace's entries, plus sign-ins by its members.
            var memberIds = await db.WorkspaceMembers.Where(m => m.WorkspaceId == access.Workspace.Id)
                .Select(m => m.UserId.ToString()).ToListAsync(ct);
            // The details are JSON, so the search reads them as text.
            var (like, exact) = (Like(q), q?.Trim());
            var found = like is null ? db.ActivityLog : db.ActivityLog.FromSqlInterpolated(
                $"SELECT * FROM activity_log WHERE action ILIKE {like} OR details::text ILIKE {like} OR request_id = {exact}");
            var rows = found.AsNoTracking()
                .Where(a => a.WorkspaceId == access.Workspace.Id ||
                            (a.WorkspaceId == null && a.Action == ActivityActions.LoginSucceeded && memberIds.Contains(a.Actor)));
            if (who == "echo") rows = rows.Where(a => !memberIds.Contains(a.Actor));
            if (who == "people") rows = rows.Where(a => memberIds.Contains(a.Actor));
            if (who == "problems") rows = rows.Where(a => a.Action.Contains("fail"));
            if (before is { } b) rows = rows.Where(a => a.Id < b);
            var page = await rows.OrderByDescending(a => a.Id).Take(PageSize).Select(a => new { a.Id, a.Actor, a.Action, a.Details, a.RequestId, a.CreatedAt }).ToListAsync(ct);
            var names = await db.Users.AsNoTracking().Where(u => memberIds.Contains(u.Id.ToString())).ToDictionaryAsync(u => u.Id.ToString(), u => u.DisplayName, ct);
            return Results.Ok(page.Select(a => new ActivityDto(a.Id, names.GetValueOrDefault(a.Actor, a.Actor), a.Action, a.Details, a.RequestId, a.CreatedAt,
                SignalDesk.Core.Echo.ActivityText.Sentence(a.Action, a.Details))));
        });

        // Day 12: the outside services, how they are doing, and every call to them. They serve the whole server, so only real workspaces' owners see them.
        ws.MapGet("/services", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, ProviderMonitor monitor, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            return CanSeeServices(access) ? Results.Ok(monitor.Health()) : WorkspaceAccess.Forbidden("Only the owner of a real workspace can see the services.");
        });

        ws.MapGet("/services/calls", async (string slug, string? provider, bool? problems, string? requestId, long? before, ClaimsPrincipal principal, SignalDeskDbContext db, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!CanSeeServices(access)) return WorkspaceAccess.Forbidden("Only the owner of a real workspace can see the services.");
            var rows = db.ProviderCalls.AsNoTracking().AsQueryable();
            if (!string.IsNullOrEmpty(provider)) rows = rows.Where(c => c.Provider == provider);
            if (problems == true) rows = rows.Where(c => c.Error != null || c.Attempts > 1);
            if (!string.IsNullOrWhiteSpace(requestId)) rows = rows.Where(c => c.RequestId == requestId.Trim());
            if (before is { } b) rows = rows.Where(c => c.Id < b);
            return Results.Ok(await rows.OrderByDescending(c => c.Id).Take(PageSize).ToListAsync(ct));
        });

        // Day 12: proves that alerts reach the owner's phone.
        ws.MapPost("/services/test-alert", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, SignalDesk.Infrastructure.Telegram.TelegramClient telegram, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!CanSeeServices(access)) return WorkspaceAccess.Forbidden("Only the owner of a real workspace can send a test alert.");
            if (!telegram.IsConfigured) return Results.Problem("Telegram is not set up on this server.", statusCode: StatusCodes.Status409Conflict);
            try { await telegram.SendMessageAsync(telegram.OwnerChatId, "🔔 <b>Test alert</b>\nThis is where SignalDesk tells you when a service stops answering. Nothing is wrong.", null, ct); }
            catch (HttpRequestException ex) { return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway); }
            return Results.Ok(new { message = "Sent to your Telegram." });
        });

        ws.MapPost("/test-email", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, IEmailSender email,
            IActivityLogger activity, HttpContext http, ILoggerFactory logs) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanSendTestEmail(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can send a test email.");

            var to = principal.FindFirstValue("email") ?? "";
            try
            {
                await email.SendAsync(to, $"SignalDesk test email — {access.Workspace.Name}",
                    $"Hello from Echo.\n\nThis is a test email from the {access.Workspace.Name} workspace.\nRequest id: {http.TraceIdentifier}", ct: http.RequestAborted);
            }
            catch (Exception ex)
            {
                logs.CreateLogger("SignalDesk.Email").LogWarning(ex, "Test email failed");
                return Results.Problem("The email could not be sent. On the laptop: is Mailpit running? On the server: check the Brevo settings.", statusCode: StatusCodes.Status502BadGateway);
            }
            await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.TestEmailSent,
                new { to }, http.TraceIdentifier);
            return Results.Ok(new { sentTo = to });
        });
    }

    private static async Task<List<WorkspaceDto>> MyWorkspaces(SignalDeskDbContext db, Guid userId)
    {
        var rows = await db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.UserId == userId)
            .Select(m => new { m.Workspace, m.Role, Color = m.Workspace!.BrandProfile!.AccentColor, Language = m.Workspace.BrandProfile.ShortLanguage })
            .ToListAsync();
        return rows
            .Where(r => r.Workspace is not null)
            .OrderBy(r => r.Workspace!.Name)
            .Select(r => new WorkspaceDto(r.Workspace!.Id, r.Workspace.Slug, r.Workspace.Name, r.Workspace.Kind.ToString(),
                r.Role.ToString(), r.Workspace.PermissionLevel.ToString(), r.Workspace.Timezone,
                r.Workspace.NewsShift, string.IsNullOrEmpty(r.Color) ? "#0F766E" : r.Color, string.IsNullOrEmpty(r.Language) ? "en" : r.Language))
            .ToList();
    }

    private static BrandProfileDto ToDto(BrandProfile p, bool canEdit) => new(
        p.Voice, p.Audience, p.ToneFormal, p.ToneTechnical, p.ToneOpinion,
        p.BannedWords, p.DefaultHashtags, p.Languages, p.UpdatedAt, canEdit, p.BannedTopics);
}
