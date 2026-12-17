using System.Text.Json;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Activity;

public interface IActivityLogger
{
    Task LogAsync(Guid? workspaceId, string actor, string action, object? details = null, string? requestId = null,
        CancellationToken ct = default);
}

public sealed class ActivityLogger(SignalDeskDbContext db, TimeProvider clock) : IActivityLogger
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task LogAsync(Guid? workspaceId, string actor, string action, object? details = null, string? requestId = null,
        CancellationToken ct = default)
    {
        db.ActivityLog.Add(new ActivityLogEntry
        {
            WorkspaceId = workspaceId,
            Actor = actor,
            Action = action,
            Details = details is null ? "{}" : JsonSerializer.Serialize(details, Json),
            RequestId = requestId,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync(ct);
    }
}
