using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Api.Endpoints;

public sealed record WorkspaceMembership(Workspace Workspace, Role Role);

public static class WorkspaceAccess
{
    /// <summary>The workspace and the caller's role in it, or null when they are not a member (answered as 404).</summary>
    public static async Task<WorkspaceMembership?> FindAsync(SignalDeskDbContext db, ClaimsPrincipal user, string slug,
        CancellationToken ct = default)
    {
        var userId = user.UserId();
        var row = await db.WorkspaceMembers
            .Where(m => m.UserId == userId && m.Workspace!.Slug == slug)
            .Select(m => new { m.Workspace, m.Role })
            .SingleOrDefaultAsync(ct);
        return row?.Workspace is null ? null : new WorkspaceMembership(row.Workspace, row.Role);
    }

    public static IResult NotFound() =>
        Results.Problem("Workspace not found.", statusCode: StatusCodes.Status404NotFound);

    public static IResult Forbidden(string message) =>
        Results.Problem(message, statusCode: StatusCodes.Status403Forbidden);
}
