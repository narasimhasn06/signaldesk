using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Uploads;

namespace SignalDesk.Api.Endpoints;

public sealed record UploadDto(Guid Id, string FileName, bool Ready, long Bytes, double DurationSeconds, int Width, int Height, bool IsShort, string? VideoUrl, string? ThumbnailUrl,
    bool ToYouTube, string Title, string Description, IReadOnlyList<string> Tags, string? PlaylistId, string? PlaylistTitle, string CategoryId, bool MadeForKids, string Privacy,
    bool? AiContent, bool ToInstagram, string Caption, bool ShareToFeed, string PinnedComment, DateTime CreatedAt, DateTime? ApprovedAt, bool CanEdit,
    IReadOnlyList<UploadChannel> Channels, IReadOnlyList<string> Hints);
public sealed record UploadCategoryDto(string Id, string Name);
public sealed record UploadListDto(IReadOnlyList<UploadDto> Uploads, bool CanEdit, bool CanApprove, string? NotHere, long MaxBytes, IReadOnlyList<UploadCategoryDto> Categories);
public sealed record UploadActionDto(string Message, UploadDto? Upload, string? UploadUrl = null, string? ContentType = null, string? Warning = null);
public sealed record UploadThumbnailDto(string UploadUrl, string Key);
public sealed record ThumbnailArrived(string? Key);
public sealed record ApproveUpload(DateTime? At);
public sealed record UploadTextInput(string? Text);

/// <summary>Day 13: the owner's own videos. Files go from the browser straight to R2; these calls only carry the card.</summary>
public static class UploadEndpoints
{
    public static void MapUploadEndpoints(this WebApplication app)
    {
        var ws = app.MapGroup("/api/workspaces/{slug}/uploads");

        ws.MapGet("", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var rows = await db.Uploads.AsNoTracking().Where(u => u.WorkspaceId == access.Workspace.Id).OrderByDescending(u => u.CreatedAt).Take(50).ToListAsync(ct);
            var list = new List<UploadDto>();
            foreach (var u in rows) list.Add(await ToDtoAsync(u, access, uploads, storage, ct));
            return Results.Ok(new UploadListDto(list, RoleRules.CanEditUploads(access.Role), RoleRules.CanApprove(access.Role), uploads.NotHere(access.Workspace), UploadRules.MaxBytes,
                [.. UploadRules.Categories.Select(c => new UploadCategoryDto(c.Key, c.Value))]));
        });

        ws.MapPost("", async (string slug, NewUpload input, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditUploads(access.Role)) return WorkspaceAccess.Forbidden("Only the owner or an editor can add videos.");
            var before = await db.Uploads.AsNoTracking().AnyAsync(u => u.WorkspaceId == access.Workspace.Id && u.FileName == input.FileName && u.Bytes == input.Bytes, ct);
            var r = await uploads.CreateAsync(access.Workspace, input, principal.UserId().ToString(), http.TraceIdentifier, ct);
            if (!r.Ok) return Problem(r.Message);
            return Results.Ok(new UploadActionDto(r.Message, await ToDtoAsync(r.Upload!, access, uploads, storage, ct), r.UploadUrl, r.Upload!.ContentType,
                before ? "A video with this name and size was added before. Check that it isn't published already." : null));
        });

        // What a project's text file says, for the card's fields. Nothing is stored.
        ws.MapPost("/read-text", async (string slug, UploadTextInput input, ClaimsPrincipal principal, SignalDeskDbContext db, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditUploads(access.Role)) return WorkspaceAccess.Forbidden("Only the owner or an editor can add videos.");
            return input.Text is { Length: > 200_000 } ? Problem("That text file is too long.") : Results.Ok(UploadText.Read(input.Text));
        });

        ws.MapPost("/{id:guid}/arrived", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage, CancellationToken ct) =>
            ActAsync(slug, id, principal, db, uploads, storage, false, (u, _) => uploads.ArrivedAsync(u, ct), ct));

        ws.MapPost("/{id:guid}/thumbnail", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditUploads(access.Role)) return WorkspaceAccess.Forbidden("Only the owner or an editor can change this video.");
            if (await uploads.FindAsync(access.Workspace.Id, id, ct) is not { } u) return Missing();
            var url = uploads.ThumbnailUploadUrl(u, out var key);
            return Results.Ok(new UploadThumbnailDto(url, key));
        });

        ws.MapPost("/{id:guid}/thumbnail/arrived", (string slug, Guid id, ThumbnailArrived input, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage, CancellationToken ct) =>
            ActAsync(slug, id, principal, db, uploads, storage, false, (u, _) => uploads.ThumbnailArrivedAsync(u, input.Key, ct), ct));

        ws.MapPut("/{id:guid}", (string slug, Guid id, UploadFields input, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage, CancellationToken ct) =>
            ActAsync(slug, id, principal, db, uploads, storage, false, (u, _) => uploads.SaveAsync(u, input, ct), ct));

        ws.MapDelete("/{id:guid}", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage, HttpContext http, CancellationToken ct) =>
            ActAsync(slug, id, principal, db, uploads, storage, false, (u, _) => uploads.DeleteAsync(u, principal.UserId().ToString(), http.TraceIdentifier, ct), ct));

        ws.MapPost("/{id:guid}/approve", (string slug, Guid id, ApproveUpload input, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage, HttpContext http, CancellationToken ct) =>
            ActAsync(slug, id, principal, db, uploads, storage, true, (u, w) => uploads.ApproveAsync(u, w, input.At, principal.UserId().ToString(), http.TraceIdentifier, ct), ct));

        ws.MapPost("/{id:guid}/thumbnail/again", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage, CancellationToken ct) =>
            ActAsync(slug, id, principal, db, uploads, storage, true, (u, _) => uploads.ThumbnailAgainAsync(u, ct), ct));

        ws.MapDelete("/{id:guid}/schedule", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage, HttpContext http, CancellationToken ct) =>
            ActAsync(slug, id, principal, db, uploads, storage, true, (u, _) => uploads.CancelAllAsync(u, principal.UserId().ToString(), http.TraceIdentifier, ct), ct));

        ws.MapDelete("/{id:guid}/schedule/{scheduleId:guid}", (string slug, Guid id, Guid scheduleId, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage, HttpContext http, CancellationToken ct) =>
            ActAsync(slug, id, principal, db, uploads, storage, true, (u, _) => uploads.CancelAsync(u, scheduleId, principal.UserId().ToString(), http.TraceIdentifier, ct), ct));
    }

    private static IResult Problem(string message) => Results.Problem(message, statusCode: StatusCodes.Status409Conflict);
    private static IResult Missing() => Results.Problem("Video not found.", statusCode: StatusCodes.Status404NotFound);

    private static async Task<IResult> ActAsync(string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, UploadService uploads, IMediaStorage storage,
        bool ownerOnly, Func<Upload, Workspace, Task<UploadResult>> act, CancellationToken ct)
    {
        var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
        if (access is null) return WorkspaceAccess.NotFound();
        if (ownerOnly ? !RoleRules.CanApprove(access.Role) : !RoleRules.CanEditUploads(access.Role))
            return WorkspaceAccess.Forbidden(ownerOnly ? "Only the workspace owner can approve videos." : "Only the owner or an editor can change this video.");
        if (await uploads.FindAsync(access.Workspace.Id, id, ct) is not { } u) return Missing();
        var r = await act(u, access.Workspace);
        return r.Ok ? Results.Ok(new UploadActionDto(r.Message, r.Upload is null ? null : await ToDtoAsync(r.Upload, access, uploads, storage, ct))) : Problem(r.Message);
    }

    private static async Task<UploadDto> ToDtoAsync(Upload u, WorkspaceMembership access, UploadService uploads, IMediaStorage storage, CancellationToken ct)
    {
        var channels = await uploads.StatesAsync(u, access.Workspace, ct);
        var locked = channels.Any(c => c.State is "Scheduled" or "Publishing");
        return new(u.Id, u.FileName, u.Ready, u.Bytes, u.DurationSeconds, u.Width, u.Height, UploadRules.IsShort(u), u.Ready ? storage.PublicUrl(u.VideoKey) : null,
            u.ThumbnailKey is { } t ? storage.PublicUrl(t) : null, u.ToYouTube, u.Title, u.Description, u.Tags, u.PlaylistId, u.PlaylistTitle, u.CategoryId, u.MadeForKids, u.Privacy,
            u.AiContent, u.ToInstagram, u.Caption, u.ShareToFeed, u.PinnedComment, u.CreatedAt, u.ApprovedAt, RoleRules.CanEditUploads(access.Role) && !locked, channels, UploadRules.Hints(u));
    }
}
