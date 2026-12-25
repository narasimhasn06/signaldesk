using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Brand;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Email;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Api.Endpoints;

public sealed record WorkspaceDto(Guid Id, string Slug, string Name, string Kind, string Role, string PermissionLevel, string Timezone);
public sealed record MeDto(Guid Id, string Email, string Name, bool IsDemo, IReadOnlyList<WorkspaceDto> Workspaces);
public sealed record BrandProfileDto(
    string Voice, string Audience, int ToneFormal, int ToneTechnical, int ToneOpinion,
    IReadOnlyList<string> BannedWords, IReadOnlyList<string> DefaultHashtags, IReadOnlyList<string> Languages,
    DateTime UpdatedAt, bool CanEdit, IReadOnlyList<string> BannedTopics);
public sealed record ActivityDto(long Id, string Actor, string Action, string Details, string? RequestId, DateTime CreatedAt);

public static class WorkspaceEndpoints
{
    public static void MapWorkspaceEndpoints(this WebApplication app)
    {
        app.MapGet("/api/me", async (ClaimsPrincipal principal, SignalDeskDbContext db) =>
        {
            var userId = principal.UserId();
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId);
            if (user is null) return Results.Unauthorized();
            return Results.Ok(new MeDto(user.Id, user.Email, user.DisplayName, user.IsDemo, await MyWorkspaces(db, userId)));
        });

        app.MapGet("/api/workspaces", async (ClaimsPrincipal principal, SignalDeskDbContext db) =>
            Results.Ok(await MyWorkspaces(db, principal.UserId())));

        var ws = app.MapGroup("/api/workspaces/{slug}");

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

        ws.MapGet("/activity", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanSeeActivity(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can see the activity log.");

            // This workspace's entries, plus sign-ins by its members.
            var memberIds = await db.WorkspaceMembers.Where(m => m.WorkspaceId == access.Workspace.Id)
                .Select(m => m.UserId.ToString()).ToListAsync();
            var rows = await db.ActivityLog.AsNoTracking()
                .Where(a => a.WorkspaceId == access.Workspace.Id ||
                            (a.WorkspaceId == null && a.Action == ActivityActions.LoginSucceeded && memberIds.Contains(a.Actor)))
                .OrderByDescending(a => a.Id).Take(100)
                .Select(a => new ActivityDto(a.Id, a.Actor, a.Action, a.Details, a.RequestId, a.CreatedAt))
                .ToListAsync();
            return Results.Ok(rows);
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
            .Select(m => new { m.Workspace, m.Role })
            .ToListAsync();
        return rows
            .Where(r => r.Workspace is not null)
            .OrderBy(r => r.Workspace!.Name)
            .Select(r => new WorkspaceDto(r.Workspace!.Id, r.Workspace.Slug, r.Workspace.Name, r.Workspace.Kind.ToString(),
                r.Role.ToString(), r.Workspace.PermissionLevel.ToString(), r.Workspace.Timezone))
            .ToList();
    }

    private static BrandProfileDto ToDto(BrandProfile p, bool canEdit) => new(
        p.Voice, p.Audience, p.ToneFormal, p.ToneTechnical, p.ToneOpinion,
        p.BannedWords, p.DefaultHashtags, p.Languages, p.UpdatedAt, canEdit, p.BannedTopics);
}
