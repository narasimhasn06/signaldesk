using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Api.Endpoints;

public static class IntegrationEndpoints
{
    public static void MapIntegrationEndpoints(this WebApplication app)
    {
        // Which outside services have their keys set. Names and true/false only: never a key or a part of one.
        app.MapGet("/api/integrations/status", async (ClaimsPrincipal principal, SignalDeskDbContext db,
            IntegrationStatusReader reader, CancellationToken ct) =>
        {
            var userId = principal.UserId();
            var isOwner = await db.WorkspaceMembers.AnyAsync(m => m.UserId == userId && m.Role == Role.Owner, ct);
            if (!isOwner) return WorkspaceAccess.Forbidden("Only a workspace owner can see the integration status.");
            return Results.Ok(reader.Read());
        });
    }
}
