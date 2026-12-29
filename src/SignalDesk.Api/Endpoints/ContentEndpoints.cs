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

/// <summary>Day 9: the Short on YouTube. State: NotAllowed, NotReady, Ready, Failed, Uploading or Uploaded.</summary>
public sealed record YouTubeDto(string State, string Reason, bool Connected, int Remaining, int MaxPerDay, bool CanUpload,
    string? VideoId, string? Url, string? StudioUrl, string? Privacy, DateTime? ScheduledAt, DateTime? UploadedAt, DateTime? CheckedAt,
    string? UploadedByName, string? LastError, bool ByHand, bool ThumbnailSet, string? PlaylistTitle, string? Account);

public sealed record YouTubeUploadInput(string? Privacy, DateTime? PublishAt);

/// <summary>Day 10: the Short on Instagram. State: NotAllowed, NotReady, Ready, Failed, Scheduled, Queued, Publishing or Published.</summary>
public sealed record InstagramDto(string State, string Reason, bool Connected, string? Account, bool CanPublish, string? MediaId, string? Url,
    DateTime? PublishedAt, string? PublishedByName, string? LastError, bool CoverSet, DateTime? ScheduledFor);

/// <summary>Day 13: which account, and a token of its own when the server's doesn't cover it. The token is never sent back or logged.</summary>
public sealed record InstagramConnectInput(string? AccountId, string? Token);
public sealed record InstagramPublishInput(bool? ShareToFeed);

/// <summary>Day 10: a waiting (or running) post of this pack. Warning says why it would not go out as things stand.</summary>
public sealed record ScheduleDto(Guid Id, string Channel, DateTime At, string Status, string? Privacy, bool ShareToFeed, string? Warning, bool CanCancel);

public sealed record ScheduleInput(string? Channel, DateTime? At, string? Privacy, bool? ShareToFeed);

public sealed record YouTubeManualInput(string? Url);

public sealed record YouTubePlaylistInput(string? PlaylistId);

public sealed record PackDto(Guid Id, Guid TopicId, string TopicTitle, string Status, string? StatusReason, DateTime CreatedAt, DateTime UpdatedAt,
    string WrittenBy, string CheckedBy, DateTime? CheckedAt, IReadOnlyList<string> Notes, IReadOnlyList<DraftDto> Drafts,
    IReadOnlyList<ClaimDto> Claims, IReadOnlyList<PackSourceDto> Sources, IReadOnlyList<PublicationDto> Publications, ApprovalDto Approval,
    bool CanEdit, bool CanApprove, bool TelegramReady, DateTime? SentAt, DateTime? ApprovedAt, string? ApprovedVia, string? ApprovedByName,
    VideoApprovalDto Video, bool CanRequestApproval, YouTubeDto YouTube, InstagramDto Instagram, IReadOnlyList<ScheduleDto> Schedules, PackSignal Signal);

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
                    Url = db.Publications.Where(x => x.PackId == p.Id && x.Succeeded && x.Channel == ContentChannel.LinkedIn).Select(x => x.Url).FirstOrDefault(),
                }).ToListAsync(ct);
            return Results.Ok(new PackListDto(rows.Select(r => new PackSummaryDto(r.Id, r.TopicId, r.Title ?? "", r.Status.ToString(), r.CreatedAt,
                r.UpdatedAt, r.Claims, r.Unsupported, r.WrittenBy, r.Url)).ToList(), RoleRules.CanEditDrafts(access.Role)));
        });

        ws.MapGet("/packs/{id:guid}", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs, ChannelPublishers youTube,
            CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var pack = await packs.FindAsync(id, ct);
            if (pack is null || pack.WorkspaceId != access.Workspace.Id) return PackNotFound();
            return Results.Ok(await ToDtoAsync(pack, access, db, packs, youTube, ct));
        });

        // Write the pack for a picked topic now (the Pick also starts it in the background), or return the one it has.
        ws.MapPost("/topics/{id:guid}/pack", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditDrafts(access.Role)) return WorkspaceAccess.Forbidden("Your role cannot write content packs.");
            var topic = await db.Topics.SingleOrDefaultAsync(t => t.Id == id && t.WorkspaceId == access.Workspace.Id, ct);
            if (topic is null) return Results.Problem("Topic not found.", statusCode: StatusCodes.Status404NotFound);
            var result = await packs.BuildAsync(topic, principal.UserId().ToString(), http.TraceIdentifier, Finish);
            return await ActionResult(result, access, db, packs, youTube, ct);
        });

        ws.MapPut("/packs/{id:guid}/drafts/{channel}", async (string slug, Guid id, string channel, DraftInput input, ClaimsPrincipal principal,
            SignalDeskDbContext db, ContentPackService packs, ChannelPublishers youTube, IServiceScopeFactory scopes, HttpContext http, CancellationToken ct) =>
        {
            var ch = FactChecker.Channel(channel);
            if (ch is null) return Results.Problem("Unknown channel: use linkedin, script, youtube or instagram.", statusCode: StatusCodes.Status404NotFound);
            var trace = http.TraceIdentifier;
            return await LongAction(slug, id, principal, db, packs, youTube, scopes, ct, RoleRules.CanEditDrafts, "Your role cannot edit drafts.",
                (service, p) => service.EditAsync(p, ch.Value, input, principal.UserId().ToString(), trace, Finish));
        });

        ws.MapPost("/packs/{id:guid}/regenerate", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs, ChannelPublishers youTube,
            IServiceScopeFactory scopes, HttpContext http, CancellationToken ct) =>
        {
            var trace = http.TraceIdentifier;
            return LongAction(slug, id, principal, db, packs, youTube, scopes, ct, RoleRules.CanEditDrafts, "Your role cannot regenerate drafts.",
                (service, p) => service.RegenerateAsync(p, principal.UserId().ToString(), trace, Finish));
        });

        ws.MapPost("/packs/{id:guid}/{what:regex(^(discard|restore)$)}", (string slug, Guid id, string what, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanApprove, "Only the workspace owner can discard a draft.",
                p => what == "discard" ? packs.DiscardAsync(p, principal.UserId().ToString(), http.TraceIdentifier, ct) : packs.BringBackAsync(p, principal.UserId().ToString(), http.TraceIdentifier, ct)));

        // Day 8: ?channel=linkedin (the default) approves the post; ?channel=video approves the finished Short.
        ws.MapPost("/packs/{id:guid}/approve", (string slug, Guid id, string? channel, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
            channel is null or "linkedin"
                ? PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanApprove, "Only the workspace owner can approve.",
                    p => packs.ApproveAsync(p, principal.UserId().ToString(), "web", http.TraceIdentifier, ct))
                : channel == "video"
                    ? PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanApprove, "Only the workspace owner can approve.",
                        p => packs.ApproveVideoAsync(p, principal.UserId().ToString(), "web", http.TraceIdentifier, ct))
                    : Task.FromResult(Results.Problem("Approve linkedin or video.", statusCode: StatusCodes.Status400BadRequest)));

        // Day 8: one draft rewritten with an instruction ("shorter hook"); the claims of that draft are checked again.
        ws.MapPost("/packs/{id:guid}/drafts/{channel}/rewrite", async (string slug, Guid id, string channel, RewriteInput input,
            ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs, ChannelPublishers youTube, IServiceScopeFactory scopes, HttpContext http, CancellationToken ct) =>
        {
            var ch = FactChecker.Channel(channel);
            if (ch is null) return Results.Problem("Unknown channel: use linkedin, script, youtube or instagram.", statusCode: StatusCodes.Status404NotFound);
            var trace = http.TraceIdentifier;
            return await LongAction(slug, id, principal, db, packs, youTube, scopes, ct, RoleRules.CanEditDrafts, "Your role cannot rewrite drafts.",
                (service, p) => service.RewriteDraftAsync(p, ch.Value, input.Instruction ?? "", principal.UserId().ToString(), trace, Finish));
        });

        // Day 8: every version of one draft, newest first, for the history drawer.
        ws.MapGet("/packs/{id:guid}/drafts/{channel}/versions", async (string slug, Guid id, string channel, ClaimsPrincipal principal,
            SignalDeskDbContext db, ContentPackService packs, ChannelPublishers youTube, CancellationToken ct) =>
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
            ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
        {
            var ch = FactChecker.Channel(channel);
            if (ch is null) return Results.Problem("Unknown channel.", statusCode: StatusCodes.Status404NotFound);
            return await PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanEditDrafts, "Your role cannot restore drafts.",
                p => packs.RestoreAsync(p, ch.Value, version, principal.UserId().ToString(), http.TraceIdentifier, ct));
        });

        // Day 8: an editor asks the owner to approve (the draft goes to the owner's Telegram).
        ws.MapPost("/packs/{id:guid}/request-approval", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanEditDrafts, "Your role cannot ask for approval.",
                p => packs.RequestApprovalAsync(p, principal.UserId().ToString(), http.TraceIdentifier, ct)));

        // After connecting LinkedIn: publish a pack that was approved earlier and stopped at ready to publish.
        ws.MapPost("/packs/{id:guid}/publish", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs, ChannelPublishers youTube,
            HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanApprove, "Only the workspace owner can publish.",
                p => packs.PublishAsync(p, principal.UserId().ToString(), http.TraceIdentifier, ct)));

        // Day 9: upload the approved Short to the workspace's YouTube channel (owner only, once per pack).
        ws.MapPost("/packs/{id:guid}/youtube", (string slug, Guid id, YouTubeUploadInput? input, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanApprove, "Only the workspace owner can upload to YouTube.",
                p => youTube.YouTube.UploadAsync(p, new UploadRequest(input?.Privacy, input?.PublishAt), principal.UserId().ToString(), http.TraceIdentifier, ct)));

        // Day 9: the owner uploaded the Short by hand in YouTube Studio and pastes its link (no API quota used).
        ws.MapPost("/packs/{id:guid}/youtube/manual", (string slug, Guid id, YouTubeManualInput input, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanApprove, "Only the workspace owner can record a YouTube upload.",
                p => youTube.YouTube.RecordManualAsync(p, input.Url, principal.UserId().ToString(), http.TraceIdentifier, ct)));

        // Day 9: set the Short's thumbnail and add it to the chosen playlist, for the pack's recorded video.
        ws.MapPost("/packs/{id:guid}/youtube/extras", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanApprove, "Only the workspace owner can change the video on YouTube.",
                p => youTube.YouTube.ApplyExtrasAsync(p, principal.UserId().ToString(), http.TraceIdentifier, ct)));

        // Day 9: read the video's privacy back from YouTube (private, unlisted or public; processing state).
        ws.MapPost("/packs/{id:guid}/youtube/refresh", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanEditDrafts, "Your role cannot check YouTube.",
                p => youTube.YouTube.RefreshAsync(p, ct)));

        // Day 10: publish the approved Short on Instagram as a Reel. Meta needs a minute to process it, so it is queued and
        // the scheduler publishes it (the Studio polls the pack).
        ws.MapPost("/packs/{id:guid}/instagram", (string slug, Guid id, InstagramPublishInput? input, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanApprove, "Only the workspace owner can publish to Instagram.",
                p => youTube.Schedules.ScheduleAsync(p, new ScheduleRequest("instagram", null, null, input?.ShareToFeed ?? true),
                    principal.UserId().ToString(), http.TraceIdentifier, ct)));

        // Day 10: schedule one channel of the pack (linkedin approves the post for that time; youtube and instagram need the Short approved).
        ws.MapPost("/packs/{id:guid}/schedule", (string slug, Guid id, ScheduleInput input, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
            input.At is null
                ? Task.FromResult(Results.Problem("Pick a date and time.", statusCode: StatusCodes.Status400BadRequest))
                : PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanApprove, "Only the workspace owner can schedule posts.",
                    p => youTube.Schedules.ScheduleAsync(p, new ScheduleRequest(input.Channel, input.At, input.Privacy, input.ShareToFeed),
                        principal.UserId().ToString(), http.TraceIdentifier, ct)));

        ws.MapDelete("/packs/{id:guid}/schedule/{scheduleId:guid}", (string slug, Guid id, Guid scheduleId, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, ChannelPublishers youTube, HttpContext http, CancellationToken ct) =>
            PackAction(slug, id, principal, db, packs, youTube, ct, RoleRules.CanApprove, "Only the workspace owner can cancel schedules.",
                p => youTube.Schedules.CancelAsync(p, scheduleId, principal.UserId().ToString(), http.TraceIdentifier, ct)));

        // Day 10: the calendar. ?from=&to= (UTC) or ?week=2026-12-21&offset=330 (the browser's minutes ahead of UTC).
        ws.MapGet("/calendar", async (string slug, DateTime? from, DateTime? to, DateTime? week, int? offset, ClaimsPrincipal principal,
            SignalDeskDbContext db, ChannelPublishers pubs, TimeProvider clock, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var (f, t) = ScheduleRules.Week(ScheduleRules.Utc(week ?? clock.GetUtcNow().UtcDateTime), Math.Clamp(offset ?? 0, -840, 840));
            if (from is not null && to is not null) (f, t) = (ScheduleRules.Utc(from.Value), ScheduleRules.Utc(to.Value));
            if (t <= f || t - f > TimeSpan.FromDays(62)) return Results.Problem("Ask for at most 62 days.", statusCode: StatusCodes.Status400BadRequest);
            var items = await pubs.Schedules.CalendarAsync(access.Workspace.Id, f, t, RoleRules.CanApprove(access.Role), ct);
            return Results.Ok(new { from = f, to = t, items, canSchedule = RoleRules.CanApprove(access.Role) });
        });

        ws.MapPost("/packs/{id:guid}/send", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs, ChannelPublishers youTube,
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
            return Results.Ok(new PackActionDto("Sent to Telegram.", await ToDtoAsync(pack, access, db, packs, youTube, ct)));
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

        // Channels: LinkedIn (Day 5), YouTube (Day 9) and Instagram (Day 10).
        ws.MapGet("/channels", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, LinkedInConnector linkedIn,
            YouTubeConnector youTube, InstagramConnector instagram, IOptions<SignalDesk.Infrastructure.Integrations.YouTubeOptions> yt, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var states = new[] { await linkedIn.StateAsync(access.Workspace, ct), await youTube.StateAsync(access.Workspace, ct),
                await instagram.StateAsync(access.Workspace, ct) };
            return Results.Ok(new
            {
                channels = states, canManage = RoleRules.CanConnectChannels(access.Role),
                youTube = new { maxUploadsPerDay = yt.Value.MaxUploadsPerDay, refreshTokenDays = yt.Value.RefreshTokenDays },
            });
        });

        // Day 10: Instagram uses the system-user token from .env (no sign-in page): Connect checks it and stores it for this workspace.
        ws.MapPost("/channels/instagram/accounts", async (string slug, InstagramConnectInput? input, ClaimsPrincipal principal, SignalDeskDbContext db, InstagramConnector instagram, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanConnectChannels(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can connect channels.");
            if (instagram.CannotConnect(access.Workspace) is { } why) return Results.Problem(why, statusCode: StatusCodes.Status409Conflict);
            try { return Results.Ok(await instagram.ChoicesAsync(access.Workspace, input?.Token, ct)); }
            catch (HttpRequestException ex) { return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway); }
        });

        ws.MapPost("/channels/instagram/connect", async (string slug, InstagramConnectInput? input, ClaimsPrincipal principal, SignalDeskDbContext db, InstagramConnector instagram,
            HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanConnectChannels(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can connect channels.");
            var why = instagram.CannotConnect(access.Workspace);
            if (why is not null) return Results.Problem(why, statusCode: StatusCodes.Status409Conflict);
            var result = await instagram.ConnectAsync(access.Workspace, input?.AccountId, input?.Token, principal.UserId().ToString(), http.TraceIdentifier, ct);
            return result.Ok ? Results.Ok(new { message = result.Message }) : Results.Problem(result.Message, statusCode: StatusCodes.Status502BadGateway);
        });

        ws.MapGet("/channels/instagram/limit", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, InstagramConnector instagram,
            CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            try
            {
                var l = await instagram.LimitAsync(access.Workspace.Id, ct);
                return Results.Ok(new { used = l.Used, total = l.Total, remaining = InstagramRules.Remaining(l.Used, l.Total) });
            }
            catch (HttpRequestException ex) { return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict); }
        });

        ws.MapDelete("/channels/instagram", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, InstagramConnector instagram,
            HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanConnectChannels(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can disconnect channels.");
            await instagram.DisconnectAsync(access.Workspace, principal.UserId().ToString(), http.TraceIdentifier, ct);
            return Results.NoContent();
        });

        ws.MapPost("/channels/youtube/connect", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, YouTubeConnector youTube,
            CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanConnectChannels(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can connect channels.");
            var why = youTube.CannotConnect(access.Workspace);
            if (why is not null) return Results.Problem(why, statusCode: StatusCodes.Status409Conflict);
            return Results.Ok(new { url = youTube.StartUrl(access.Workspace, principal.UserId()) });
        });

        ws.MapDelete("/channels/youtube", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, YouTubeConnector youTube,
            HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanConnectChannels(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can disconnect channels.");
            await youTube.DisconnectAsync(access.Workspace, principal.UserId().ToString(), http.TraceIdentifier, ct);
            return Results.NoContent();
        });

        // Day 9: the channel's playlists, and the one every upload is added to.
        ws.MapGet("/channels/youtube/playlists", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, YouTubeConnector connector,
            YouTubeClient client, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanConnectChannels(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can choose the playlist.");
            var settings = await db.ContentSettings.AsNoTracking().SingleOrDefaultAsync(x => x.WorkspaceId == access.Workspace.Id, ct);
            try
            {
                var (conn, token) = await connector.AccessAsync(access.Workspace.Id, ct);
                var lists = await client.ListPlaylistsAsync(token, ct);
                return Results.Ok(new
                {
                    playlists = lists, selectedId = settings?.YouTubePlaylistId, selectedTitle = settings?.YouTubePlaylistTitle,
                    canManage = SignalDesk.Infrastructure.Integrations.YouTubeOptions.CanManage(conn.Scopes),
                });
            }
            catch (HttpRequestException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
            }
        });

        ws.MapPut("/channels/youtube/playlist", async (string slug, YouTubePlaylistInput input, ClaimsPrincipal principal, SignalDeskDbContext db,
            YouTubeConnector connector, YouTubeClient client, IActivityLogger activity, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanConnectChannels(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can choose the playlist.");
            var s = await db.ContentSettings.SingleOrDefaultAsync(x => x.WorkspaceId == access.Workspace.Id, ct)
                ?? new ContentSettings { WorkspaceId = access.Workspace.Id };
            if (string.IsNullOrWhiteSpace(input.PlaylistId))
            {
                s.YouTubePlaylistId = null;
                s.YouTubePlaylistTitle = null;
            }
            else
            {
                List<YouTubePlaylist> lists;
                try
                {
                    var (_, token) = await connector.AccessAsync(access.Workspace.Id, ct);
                    lists = await client.ListPlaylistsAsync(token, ct);
                }
                catch (HttpRequestException ex)
                {
                    return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
                }
                var chosen = lists.FirstOrDefault(l => l.Id == input.PlaylistId);
                if (chosen is null) return Results.Problem("That playlist isn't on the connected channel.", statusCode: StatusCodes.Status409Conflict);
                s.YouTubePlaylistId = chosen.Id;
                s.YouTubePlaylistTitle = chosen.Title.Length > 200 ? chosen.Title[..200] : chosen.Title;
            }
            s.UpdatedAt = DateTime.UtcNow;
            if (db.Entry(s).State == EntityState.Detached) db.ContentSettings.Add(s);
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.ContentSettingsSaved,
                new { youTubePlaylist = s.YouTubePlaylistTitle }, http.TraceIdentifier, ct);
            return Results.Ok(new { selectedId = s.YouTubePlaylistId, selectedTitle = s.YouTubePlaylistTitle });
        });

        // Google sends the browser back here after the owner signs in.
        app.MapGet("/api/channels/youtube/callback", async (string? code, string? state, string? error,
            YouTubeConnector youTube, IOptions<ContentOptions> content, HttpContext http, CancellationToken ct) =>
        {
            var result = await youTube.CompleteAsync(code, state, error, http.TraceIdentifier, ct);
            var web = content.Value.WebBaseUrl.TrimEnd('/');
            var query = $"youtube={(result.Ok ? "connected" : "error")}&message={Uri.EscapeDataString(result.Message)}";
            if (result.WorkspaceSlug is not null) query += $"&workspace={Uri.EscapeDataString(result.WorkspaceSlug)}";
            return Results.Redirect($"{web}/settings?{query}");
        }).AllowAnonymous();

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

    /// <summary>Writing and checking take a minute or more: they go on when the browser's connection drops, so a pack never stays half-written.</summary>
    private static readonly CancellationToken Finish = CancellationToken.None;
    /// <summary>The hosting cuts a request off after about 100 seconds (seen as "502" on 28 Dec 2026); the answer comes before that.</summary>
    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(60);
    public const string StillWorking = "Echo is still working on this. The page updates by itself in a few minutes.";

    /// <summary>
    /// An action in which Echo writes or checks. It runs in a scope of its own: a quick one is answered as usual, a slow one goes on after
    /// the answer "still working", and the page picks up the result.
    /// </summary>
    private static async Task<IResult> LongAction(string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs, ChannelPublishers youTube,
        IServiceScopeFactory scopes, CancellationToken ct, Func<Role, bool> allowed, string forbidden, Func<ContentPackService, ContentPack, Task<PackResult>> act)
    {
        var job = Task.Run(async () =>
        {
            using var scope = scopes.CreateScope();
            var s = scope.ServiceProvider;
            var own = s.GetRequiredService<ContentPackService>();
            try { return await PackAction(slug, id, principal, s.GetRequiredService<SignalDeskDbContext>(), own, s.GetRequiredService<ChannelPublishers>(), Finish, allowed, forbidden, p => act(own, p)); }
            catch (Exception ex)
            {
                s.GetRequiredService<ILoggerFactory>().CreateLogger("SignalDesk.Studio").LogError(ex, "Studio action on pack {PackId} failed", id);
                return Results.Problem("That didn't work. Try again in a minute.", statusCode: StatusCodes.Status500InternalServerError);
            }
        }, CancellationToken.None);
        if (await Task.WhenAny(job, Task.Delay(AnswerWithin, ct)) == job || ct.IsCancellationRequested) return await job;
        var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
        var pack = access is null ? null : await packs.FindAsync(id, ct);
        return pack is null ? PackNotFound() : Results.Json(new PackActionDto(StillWorking, await ToDtoAsync(pack, access!, db, packs, youTube, ct)), statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> PackAction(string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, ContentPackService packs,
        ChannelPublishers youTube,
        CancellationToken ct, Func<Role, bool> allowed, string forbidden, Func<ContentPack, Task<PackResult>> act)
    {
        var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
        if (access is null) return WorkspaceAccess.NotFound();
        if (!allowed(access.Role)) return WorkspaceAccess.Forbidden(forbidden);
        var pack = await packs.FindAsync(id, ct);
        if (pack is null || pack.WorkspaceId != access.Workspace.Id) return PackNotFound();
        return await ActionResult(await act(pack), access, db, packs, youTube, ct);
    }

    private static async Task<IResult> ActionResult(PackResult result, WorkspaceMembership access, SignalDeskDbContext db, ContentPackService packs,
        ChannelPublishers youTube,
        CancellationToken ct)
    {
        if (result.Pack is null) return Results.Problem(result.Message, statusCode: StatusCodes.Status409Conflict);
        var dto = await ToDtoAsync(result.Pack, access, db, packs, youTube, ct);
        if (!result.Ok)
            return Results.Problem(result.Message, statusCode: StatusCodes.Status409Conflict, extensions: new Dictionary<string, object?> { ["pack"] = dto });
        return Results.Ok(new PackActionDto(result.Message, dto));
    }

    private static async Task<PackDto> ToDtoAsync(ContentPack pack, WorkspaceMembership access, SignalDeskDbContext db, ContentPackService packs,
        ChannelPublishers youTube,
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
            ContentRules.Issues(d.Channel, d.Title, d.Body, d.Tags, d.Lines, settings.AllowEmoji, banned, d.Comment),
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
            RoleRules.CanEditDrafts(access.Role) && pack.Status is not (PackStatus.Writing or PackStatus.Failed or PackStatus.Published or PackStatus.Discarded),
            await YouTubeAsync(pack, access, db, youTube, ct), await InstagramAsync(pack, access, db, youTube, ct),
            await SchedulesAsync(pack, access, youTube, ct), await packs.SignalAsync(pack, topic, ct));
    }

    private static async Task<InstagramDto> InstagramAsync(ContentPack pack, WorkspaceMembership access, SignalDeskDbContext db, ChannelPublishers pubs,
        CancellationToken ct)
    {
        var s = await pubs.Instagram.StateAsync(pack, ct);
        var post = s.Post;
        var names = await NamesAsync(db, [post?.CreatedBy ?? ""], ct);
        return new InstagramDto(s.State, s.Reason, s.Connected, s.Account, RoleRules.CanApprove(access.Role) && s.State is "Ready" or "Failed",
            post?.ExternalId, post?.Url, post?.CreatedAt, post is null ? null : Name(names, post.CreatedBy), s.LastFailure?.Error,
            post?.ThumbnailSet ?? false, s.Next?.DueAt);
    }

    private static async Task<List<ScheduleDto>> SchedulesAsync(ContentPack pack, WorkspaceMembership access, ChannelPublishers pubs, CancellationToken ct)
    {
        var list = new List<ScheduleDto>();
        foreach (var r in await pubs.Schedules.OpenAsync(pack.Id, ct))
            list.Add(new ScheduleDto(r.Id, FactChecker.Name(r.Channel), r.DueAt, r.Status.ToString(), r.Privacy, r.ShareToFeed,
                await pubs.Schedules.WarningAsync(r, pack, ct), RoleRules.CanApprove(access.Role) && r.Status == ScheduleStatus.Scheduled));
        return list;
    }

    private static async Task<YouTubeDto> YouTubeAsync(ContentPack pack, WorkspaceMembership access, SignalDeskDbContext db, ChannelPublishers youTube,
        CancellationToken ct)
    {
        var s = await youTube.YouTube.StateAsync(pack, ct);
        var up = s.Upload;
        var names = await NamesAsync(db, [up?.CreatedBy ?? ""], ct);
        return new YouTubeDto(s.State, s.Reason, s.Connected, s.Remaining, s.MaxPerDay,
            RoleRules.CanApprove(access.Role) && s.State is "Ready" or "Failed",
            up?.ExternalId, up?.Url, up?.ExternalId is { } id ? YouTubeRules.StudioUrl(id) : null, up?.Privacy, up?.ScheduledAt, up?.CreatedAt,
            up?.CheckedAt, up is null ? null : Name(names, up.CreatedBy), s.LastFailure?.Error, up is not null && up.CompositionId is null,
            up?.ThumbnailSet ?? false, up?.PlaylistId is { } pl ? await PlaylistTitleAsync(db, pack.WorkspaceId, pl, ct) : null, s.Account);
    }

    private static async Task<string> PlaylistTitleAsync(SignalDeskDbContext db, Guid workspaceId, string playlistId, CancellationToken ct)
    {
        var s = await db.ContentSettings.AsNoTracking().SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId, ct);
        return s?.YouTubePlaylistId == playlistId && s.YouTubePlaylistTitle is { Length: > 0 } t ? t : playlistId;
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
