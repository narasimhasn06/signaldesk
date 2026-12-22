using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Api.Endpoints;

public sealed record DraftDto(string Channel, int Version, int Versions, string Title, string Body, string Comment, IReadOnlyList<string> Tags,
    IReadOnlyList<string> Lines, DateTime CreatedAt, string Origin, string CreatedByName, IReadOnlyList<string> Issues, int Characters, int Words,
    bool Editable = false);

public sealed record ClaimDto(Guid Id, string Channel, string Text, string Verdict, string? SourceUrl, string? SourceName, string Reason, string CheckedBy);

public sealed record PackSourceDto(int Number, string Url, string Name, string Title);

public sealed record PublicationDto(string Channel, bool Succeeded, string? Url, string? Error, DateTime CreatedAt);

public sealed record ApprovalDto(string Decision, string Reason);

/// <summary>Day 8: the Short's own approval. State: Approved, Pending or Blocked.</summary>
public sealed record VideoApprovalDto(string State, string Decision, string Reason, DateTime? ApprovedAt, string? ApprovedByName, string? ApprovedVia,
    Guid? CompositionId, Guid? LatestCompositionId);

public sealed record DraftVersionDto(int Version, bool IsCurrent, string Title, string Body, string Comment, IReadOnlyList<string> Tags,
    IReadOnlyList<string> Lines, DateTime CreatedAt, string CreatedByName, string Origin);

public sealed record RewriteInput(string? Instruction);

public sealed record PackDto(Guid Id, Guid TopicId, string TopicTitle, string Status, string? StatusReason, DateTime CreatedAt, DateTime UpdatedAt,
    string WrittenBy, string CheckedBy, DateTime? CheckedAt, IReadOnlyList<string> Notes, IReadOnlyList<DraftDto> Drafts,
    IReadOnlyList<ClaimDto> Claims, IReadOnlyList<PackSourceDto> Sources, IReadOnlyList<PublicationDto> Publications, ApprovalDto Approval,
    bool CanEdit, bool CanApprove, bool TelegramReady, DateTime? SentAt, DateTime? ApprovedAt, string? ApprovedVia, string? ApprovedByName,
    VideoApprovalDto Video, bool CanRequestApproval);

public sealed record PackSummaryDto(Guid Id, Guid TopicId, string TopicTitle, string Status, DateTime CreatedAt, DateTime UpdatedAt,
    int Claims, int Unsupported, string WrittenBy, string? PublishedUrl);

public sealed record PackListDto(IReadOnlyList<PackSummaryDto> Packs, bool CanEdit);

public sealed record PackActionDto(string Message, PackDto Pack);

public sealed record ContentSettingsDto(string LinkPlacement, bool AllowEmoji, bool CanEdit);

public sealed record ContentSettingsInput(string LinkPlacement, bool AllowEmoji);

public static class ContentEndpoints
{
    public static void MapContentEndpoints(this WebApplication app)
    {
        var ws = app.MapGroup("/api/workspaces/{slug}");

        ws.MapGet("/packs", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var rows = await db.ContentPacks.AsNoTracking().Where(p => p.WorkspaceId == access.Workspace.Id)
                .OrderByDescending(p => p.CreatedAt).Take(30)
                .Select(p => new
                {
                    p.Id, p.TopicId, p.Status, p.CreatedAt, p.UpdatedAt, p.WrittenBy,
                    Title = db.Topics.Where(t => t.Id == p.TopicId).Select(t => t.Title).FirstOrDefault(),
                    Claims = p.Claims.Count, Unsupported = p.Claims.Count(c => c.Verdict == ClaimVerdict.Unsupported),
                    Url = db.Publications.Where(x => x.PackId == p.Id && x.Succeeded).Select(x => x.Url).FirstOrDefault(),
                }).ToListAsync(ct);
            return Results.Ok(new PackListDto(rows.Select(r => new PackSummaryDto(r.Id, r.TopicId, r.Title ?? "", r.Status.ToString(), r.CreatedAt,
                r.UpdatedAt, r.Claims, r.Unsupported, r.WrittenBy, r.Url)).ToList(), RoleRules.CanEditDrafts(access.Role)));
        });

        ws.MapGet("/packs/{id:guid}", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs,
            CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var pack = await packs.FindAsync(id, ct);
            if (pack is null || pack.WorkspaceId != access.Workspace.Id) return PackNotFound();
            return Results.Ok(await ToDtoAsync(pack, access, db, packs, ct));
        });

        // Write the pack for a picked topic now (the Pick also starts it in the background), or return the one it has.
        ws.MapPost("/topics/{id:guid}/pack", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditDrafts(access.Role)) return WorkspaceAccess.Forbidden("Your role cannot write content packs.");
            var topic = await db.Topics.SingleOrDefaultAsync(t => t.Id == id && t.WorkspaceId == access.Workspace.Id, ct);
            if (topic is null) return Results.Problem("Topic not found.", statusCode: StatusCodes.Status404NotFound);
            var result = await packs.BuildAsync(topic, principal.UserId().ToString(), http.TraceIdentifier, ct);
            return await ActionResult(result, access, db, packs, ct);
        });

        ws.MapPut("/packs/{id:guid}/drafts/{channel}", async (string slug, Guid id, string channel, DraftInput input, ClaimsPrincipal principal,
            SignalDeskDbContext db, ContentPackService packs, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditDrafts(access.Role)) return WorkspaceAccess.Forbidden("Your role cannot edit drafts.");
            var ch = FactChecker.Channel(channel);
            if (ch is null) return Results.Problem("Unknown channel: use linkedin, script, youtube or instagram.", statusCode: StatusCodes.Status404NotFound);
            var pack = await packs.FindAsync(id, ct);
            if (pack is null || pack.WorkspaceId != access.Workspace.Id) return PackNotFound();
            var result = await packs.EditAsync(pack, ch.Value, input, principal.UserId().ToString(), http.TraceIdentifier, ct);
            return await ActionResult(result, access, db, packs, ct);
        });

        ws.MapPost("/packs/{id:guid}/regenerate", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs,
            HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, ct, RoleRules.CanEditDrafts, "Your role cannot regenerate drafts.",
                p => packs.RegenerateAsync(p, principal.UserId().ToString(), http.TraceIdentifier, ct)));

        // Day 8: ?channel=linkedin (the default) approves the post; ?channel=video approves the finished Short.
        ws.MapPost("/packs/{id:guid}/approve", (string slug, Guid id, string? channel, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, HttpContext http, CancellationToken ct) =>
            channel is null or "linkedin"
                ? PackAction(slug, id, principal, db, packs, ct, RoleRules.CanApprove, "Only the workspace owner can approve.",
                    p => packs.ApproveAsync(p, principal.UserId().ToString(), "web", http.TraceIdentifier, ct))
                : channel == "video"
                    ? PackAction(slug, id, principal, db, packs, ct, RoleRules.CanApprove, "Only the workspace owner can approve.",
                        p => packs.ApproveVideoAsync(p, principal.UserId().ToString(), "web", http.TraceIdentifier, ct))
                    : Task.FromResult(Results.Problem("Approve linkedin or video.", statusCode: StatusCodes.Status400BadRequest)));

        // Day 8: one draft rewritten with an instruction ("shorter hook"); the claims of that draft are checked again.
        ws.MapPost("/packs/{id:guid}/drafts/{channel}/rewrite", async (string slug, Guid id, string channel, RewriteInput input,
            ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs, HttpContext http, CancellationToken ct) =>
        {
            var ch = FactChecker.Channel(channel);
            if (ch is null) return Results.Problem("Unknown channel: use linkedin, script, youtube or instagram.", statusCode: StatusCodes.Status404NotFound);
            return await PackAction(slug, id, principal, db, packs, ct, RoleRules.CanEditDrafts, "Your role cannot rewrite drafts.",
                p => packs.RewriteDraftAsync(p, ch.Value, input.Instruction ?? "", principal.UserId().ToString(), http.TraceIdentifier, ct));
        });

        // Day 8: every version of one draft, newest first, for the history drawer.
        ws.MapGet("/packs/{id:guid}/drafts/{channel}/versions", async (string slug, Guid id, string channel, ClaimsPrincipal principal,
            SignalDeskDbContext db, ContentPackService packs, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var ch = FactChecker.Channel(channel);
            if (ch is null) return Results.Problem("Unknown channel.", statusCode: StatusCodes.Status404NotFound);
            var pack = await packs.FindAsync(id, ct);
            if (pack is null || pack.WorkspaceId != access.Workspace.Id) return PackNotFound();
            var versions = pack.Drafts.Where(d => d.Channel == ch.Value).OrderByDescending(d => d.Version).ToList();
            var names = await NamesAsync(db, versions.Select(v => v.CreatedBy), ct);
            return Results.Ok(versions.Select(d => new DraftVersionDto(d.Version, d.IsCurrent, d.Title, d.Body, d.Comment, d.Tags, d.Lines,
                d.CreatedAt, Name(names, d.CreatedBy), d.Origin)).ToList());
        });

        // Day 8: brings back an earlier version (saved as a new version).
        ws.MapPost("/packs/{id:guid}/drafts/{channel}/versions/{version:int}/restore", async (string slug, Guid id, string channel, int version,
            ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs, HttpContext http, CancellationToken ct) =>
        {
            var ch = FactChecker.Channel(channel);
            if (ch is null) return Results.Problem("Unknown channel.", statusCode: StatusCodes.Status404NotFound);
            return await PackAction(slug, id, principal, db, packs, ct, RoleRules.CanEditDrafts, "Your role cannot restore drafts.",
                p => packs.RestoreAsync(p, ch.Value, version, principal.UserId().ToString(), http.TraceIdentifier, ct));
        });

        // Day 8: an editor asks the owner to approve (the draft goes to the owner's Telegram).
        ws.MapPost("/packs/{id:guid}/request-approval", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, ct, RoleRules.CanEditDrafts, "Your role cannot ask for approval.",
                p => packs.RequestApprovalAsync(p, principal.UserId().ToString(), http.TraceIdentifier, ct)));

        // After connecting LinkedIn: publish a pack that was approved earlier and stopped at ready to publish.
        ws.MapPost("/packs/{id:guid}/publish", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs,
            HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, ct, RoleRules.CanApprove, "Only the workspace owner can publish.",
                p => packs.PublishAsync(p, principal.UserId().ToString(), http.TraceIdentifier, ct)));

        ws.MapPost("/packs/{id:guid}/send", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs,
            TelegramClient telegram, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanApprove(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can send drafts to Telegram.");
            if (!telegram.IsConfigured)
                return Results.Problem("Telegram is not set up: TELEGRAM_BOT_TOKEN and TELEGRAM_OWNER_CHAT_ID in .env.", statusCode: StatusCodes.Status409Conflict);
            var pack = await packs.FindAsync(id, ct);
            if (pack is null || pack.WorkspaceId != access.Workspace.Id) return PackNotFound();
            var sent = await packs.SendToTelegramAsync(pack, http.TraceIdentifier, ct);
            if (!sent) return Results.Problem("Not sent: the pack is still being written, or Telegram refused it (see the API log).", statusCode: StatusCodes.Status409Conflict);
            return Results.Ok(new PackActionDto("Sent to Telegram.", await ToDtoAsync(pack, access, db, packs, ct)));
        });

        ws.MapGet("/content-settings", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var s = await packs.SettingsFor(access.Workspace.Id, ct);
            return Results.Ok(new ContentSettingsDto(s.LinkPlacement.ToString(), s.AllowEmoji, RoleRules.CanEditContentSettings(access.Role)));
        });

        ws.MapPut("/content-settings", async (string slug, ContentSettingsInput input, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, IActivityLogger activity, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditContentSettings(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can change these settings.");
            if (!Enum.TryParse<LinkPlacement>(input.LinkPlacement, ignoreCase: true, out var placement) || !Enum.IsDefined(placement))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["linkPlacement"] = ["Use Body or FirstComment."] });
            var s = await packs.SettingsFor(access.Workspace.Id, ct);
            if (db.Entry(s).State == EntityState.Detached) db.ContentSettings.Add(s);
            s.LinkPlacement = placement;
            s.AllowEmoji = input.AllowEmoji;
            s.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.ContentSettingsSaved,
                new { linkPlacement = placement.ToString(), s.AllowEmoji }, http.TraceIdentifier, ct);
            return Results.Ok(new ContentSettingsDto(s.LinkPlacement.ToString(), s.AllowEmoji, true));
        });

        // Channels: LinkedIn now; YouTube and Instagram on Days 9–10.
        ws.MapGet("/channels", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, LinkedInConnector linkedIn, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var state = await linkedIn.StateAsync(access.Workspace, ct);
            return Results.Ok(new { channels = new[] { state }, canManage = RoleRules.CanConnectChannels(access.Role) });
        });

        ws.MapPost("/channels/linkedin/connect", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, LinkedInConnector linkedIn,
            CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanConnectChannels(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can connect channels.");
            var why = linkedIn.CannotConnect(access.Workspace);
            if (why is not null) return Results.Problem(why, statusCode: StatusCodes.Status409Conflict);
            return Results.Ok(new { url = linkedIn.StartUrl(access.Workspace, principal.UserId()) });
        });

        ws.MapDelete("/channels/linkedin", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, LinkedInConnector linkedIn,
            HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanConnectChannels(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can disconnect channels.");
            await linkedIn.DisconnectAsync(access.Workspace, principal.UserId().ToString(), http.TraceIdentifier, ct);
            return Results.NoContent();
        });

        // LinkedIn sends the browser back here after the member signs in. The signed state says which workspace and owner started it.
        app.MapGet("/api/channels/linkedin/callback", async (string? code, string? state, string? error, string? error_description,
            LinkedInConnector linkedIn, IOptions<ContentOptions> content, HttpContext http, CancellationToken ct) =>
        {
            var result = await linkedIn.CompleteAsync(code, state, error_description ?? error, http.TraceIdentifier, ct);
            var web = content.Value.WebBaseUrl.TrimEnd('/');
            var query = $"linkedin={(result.Ok ? "connected" : "error")}&message={Uri.EscapeDataString(result.Message)}";
            if (result.WorkspaceSlug is not null) query += $"&workspace={Uri.EscapeDataString(result.WorkspaceSlug)}";
            return Results.Redirect($"{web}/settings?{query}");
        }).AllowAnonymous();
    }

    private static IResult PackNotFound() => Results.Problem("Content pack not found.", statusCode: StatusCodes.Status404NotFound);

    private static async Task<IResult> PackAction(string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs,
        CancellationToken ct, Func<Role, bool> allowed, string forbidden, Func<ContentPack, Task<PackResult>> act)
    {
        var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
        if (access is null) return WorkspaceAccess.NotFound();
        if (!allowed(access.Role)) return WorkspaceAccess.Forbidden(forbidden);
        var pack = await packs.FindAsync(id, ct);
        if (pack is null || pack.WorkspaceId != access.Workspace.Id) return PackNotFound();
        return await ActionResult(await act(pack), access, db, packs, ct);
    }

    private static async Task<IResult> ActionResult(PackResult result, WorkspaceMembership access, SignalDeskDbContext db, ContentPackService packs,
        CancellationToken ct)
    {
        if (result.Pack is null) return Results.Problem(result.Message, statusCode: StatusCodes.Status409Conflict);
        var dto = await ToDtoAsync(result.Pack, access, db, packs, ct);
        if (!result.Ok)
            return Results.Problem(result.Message, statusCode: StatusCodes.Status409Conflict, extensions: new Dictionary<string, object?> { ["pack"] = dto });
        return Results.Ok(new PackActionDto(result.Message, dto));
    }

    private static async Task<PackDto> ToDtoAsync(ContentPack pack, WorkspaceMembership access, SignalDeskDbContext db, ContentPackService packs,
        CancellationToken ct)
    {
        var topic = await db.Topics.AsNoTracking().SingleAsync(t => t.Id == pack.TopicId, ct);
        var settings = await packs.SettingsFor(pack.WorkspaceId, ct);
        var banned = await db.BrandProfiles.AsNoTracking().Where(b => b.WorkspaceId == pack.WorkspaceId).Select(b => b.BannedWords).FirstOrDefaultAsync(ct) ?? [];
        var sources = await packs.SourcesAsync(topic, ct);
        var publications = await db.Publications.AsNoTracking().Where(p => p.PackId == pack.Id).OrderByDescending(p => p.CreatedAt).ToListAsync(ct);
        var check = await packs.CheckAsync(pack, access.Workspace, ct);

        var names = await NamesAsync(db, pack.Drafts.Select(d => d.CreatedBy).Append(pack.ApprovedBy ?? "").Append(pack.VideoApprovedBy ?? ""), ct);
        string Name(string? who) => ContentEndpoints.Name(names, who);
        var (videoCheck, latestShort) = await packs.VideoCheckAsync(pack, ct);
        var videoApproved = ContentPackService.VideoApproved(pack, latestShort);
        var video = new VideoApprovalDto(
            videoApproved ? "Approved" : videoCheck.Decision == PublishDecision.Blocked ? "Blocked" : "Pending",
            videoCheck.Decision.ToString(), videoCheck.Reason,
            videoApproved ? pack.VideoApprovedAt : null, videoApproved ? Name(pack.VideoApprovedBy) : null, videoApproved ? pack.VideoApprovedVia : null,
            pack.VideoCompositionId, latestShort?.Id);

        var drafts = ContentPackService.Current(pack).OrderBy(d => d.Channel).Select(d => new DraftDto(
            FactChecker.Name(d.Channel), d.Version, pack.Drafts.Count(x => x.Channel == d.Channel), d.Title, d.Body, d.Comment, d.Tags, d.Lines,
            d.CreatedAt, d.Origin, Name(d.CreatedBy),
            ContentRules.Issues(d.Channel, d.Title, d.Body, d.Tags, d.Lines, settings.AllowEmoji, banned),
            d.Body.Length, ContentRules.Words(d.Body), RoleRules.CanEditDrafts(access.Role) && ContentPackService.IsEditable(pack, d.Channel))).ToList();
        var claims = pack.Claims.OrderByDescending(c => c.Verdict).ThenBy(c => c.Channel).Select(c => new ClaimDto(c.Id, FactChecker.Name(c.Channel),
            c.Text, c.Verdict.ToString(), c.SourceUrl, sources.FirstOrDefault(s => s.Url == c.SourceUrl)?.SourceName, c.Reason, c.CheckedBy)).ToList();

        return new PackDto(pack.Id, pack.TopicId, topic.Title, pack.Status.ToString(), pack.StatusReason, pack.CreatedAt, pack.UpdatedAt,
            pack.WrittenBy, pack.CheckedBy, pack.CheckedAt, pack.Notes, drafts, claims,
            sources.Select(s => new PackSourceDto(s.Number, s.Url, s.SourceName, s.Title)).ToList(),
            publications.Select(p => new PublicationDto(FactChecker.Name(p.Channel), p.Succeeded, p.Url, p.Error, p.CreatedAt)).ToList(),
            new ApprovalDto(check.Decision.ToString(), check.Reason),
            RoleRules.CanEditDrafts(access.Role) && ContentPackService.IsEditable(pack.Status),
            RoleRules.CanApprove(access.Role), packs.TelegramReady, pack.SentAt, pack.ApprovedAt, pack.ApprovedVia,
            pack.ApprovedBy is null ? null : Name(pack.ApprovedBy), video,
            RoleRules.CanEditDrafts(access.Role) && pack.Status is not (PackStatus.Writing or PackStatus.Failed or PackStatus.Published));
    }

    private static async Task<Dictionary<string, string>> NamesAsync(SignalDeskDbContext db, IEnumerable<string> who, CancellationToken ct)
    {
        var ids = who.Where(x => Guid.TryParse(x, out _)).Select(Guid.Parse).Distinct().ToList();
        return await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id.ToString(), u => u.DisplayName, ct);
    }

    private static string Name(Dictionary<string, string> names, string? who) =>
        who is null ? "" : who == "echo" ? "Echo" : who.StartsWith("telegram:", StringComparison.Ordinal) ? "Owner (Telegram)"
            : names.GetValueOrDefault(who) ?? "someone";
}
