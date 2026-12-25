using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Media;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Api.Endpoints;

public sealed record AssetDto(string Part, string Kind, string Url, double DurationSeconds, long Bytes);

public sealed record CostDto(string Item, double Units, string Unit, long Credits, decimal EstimatedUsd);

public sealed record RenderDto(Guid Id, string Status, string Step, string Engine, string VoiceId, string? BaseClip, int DraftVersion,
    string? Error, DateTime CreatedAt, DateTime? StartedAt, DateTime? FinishedAt, long? MeasuredCredits, long EstimatedCredits,
    decimal EstimatedUsd, IReadOnlyList<AssetDto> Assets, IReadOnlyList<CostDto> Costs);

public sealed record CompositionDto(Guid Id, Guid RenderId, string Status, string Step, string? Error, string? Url, string? ThumbnailUrl,
    double DurationSeconds, long Bytes, string? Music, int DraftVersion, double? EncodeSeconds, DateTime CreatedAt, DateTime? FinishedAt);

public sealed record RenderListDto(IReadOnlyList<RenderDto> Renders, bool CanRender, string? Problem, string Engine,
    long TotalCredits, decimal TotalUsd, IReadOnlyList<CompositionDto> Compositions, bool CanCompose);

public sealed record PresenterDto(string VoiceId, string AvatarEngine, IReadOnlyList<string> BaseClips, IReadOnlyList<string> Pronunciations,
    IReadOnlyList<string> AvailableClips, bool CanEdit, string? Problem, bool Fictional, string ShortLanguage, string AccentColor,
    string EndTitle, string EndSubtitle, string YouTubeHandle, string InstagramHandle);

public sealed record PresenterInput(string? VoiceId, string? AvatarEngine, IReadOnlyList<string>? BaseClips, IReadOnlyList<string>? Pronunciations,
    string? ShortLanguage = null, string? AccentColor = null, string? EndTitle = null, string? EndSubtitle = null,
    string? YouTubeHandle = null, string? InstagramHandle = null);

public static partial class MediaEndpoints
{
    public static void MapMediaEndpoints(this WebApplication app)
    {
        var ws = app.MapGroup("/api/workspaces/{slug}");

        ws.MapGet("/packs/{id:guid}/renders", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            RenderService renders, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!await db.ContentPacks.AnyAsync(p => p.Id == id && p.WorkspaceId == access.Workspace.Id, ct))
                return Results.Problem("Content pack not found.", statusCode: StatusCodes.Status404NotFound);
            return Results.Ok(await ListAsync(id, access, db, renders, ct));
        });

        // Starts a render of the pack's current Short script. Spends ElevenLabs credits, so owner only.
        ws.MapPost("/packs/{id:guid}/render", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, RenderService renders, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanRender(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can start a render (it spends ElevenLabs credits).");
            var pack = await packs.FindAsync(id, ct);
            if (pack is null || pack.WorkspaceId != access.Workspace.Id)
                return Results.Problem("Content pack not found.", statusCode: StatusCodes.Status404NotFound);
            var result = await renders.QueueAsync(pack, principal.UserId().ToString(), http.TraceIdentifier, ct);
            if (!result.Ok) return Results.Problem(result.Message, statusCode: StatusCodes.Status409Conflict);
            return Results.Ok(new { message = result.Message, renders = await ListAsync(id, access, db, renders, ct) });
        });

        // Day 8: what a new render would cost (shown before the owner confirms it).
        ws.MapGet("/packs/{id:guid}/render/estimate", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, RenderService renders, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var pack = await packs.FindAsync(id, ct);
            if (pack is null || pack.WorkspaceId != access.Workspace.Id)
                return Results.Problem("Content pack not found.", statusCode: StatusCodes.Status404NotFound);
            var profile = await db.BrandProfiles.AsNoTracking().SingleOrDefaultAsync(b => b.WorkspaceId == access.Workspace.Id, ct);
            return Results.Ok(await renders.EstimateAsync(pack, profile, ct));
        });

        // Day 7: puts the finished Short together again from the latest ready render (new cards, no new ElevenLabs charge).
        ws.MapPost("/packs/{id:guid}/compose", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            ContentPackService packs, RenderService renders, ComposeService composer, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditDrafts(access.Role)) return WorkspaceAccess.Forbidden("Your role cannot re-compose the Short.");
            var pack = await packs.FindAsync(id, ct);
            if (pack is null || pack.WorkspaceId != access.Workspace.Id)
                return Results.Problem("Content pack not found.", statusCode: StatusCodes.Status404NotFound);
            var result = await composer.QueueAsync(pack, principal.UserId().ToString(), http.TraceIdentifier, ct);
            if (!result.Ok) return Results.Problem(result.Message, statusCode: StatusCodes.Status409Conflict);
            return Results.Ok(new { message = result.Message, renders = await ListAsync(id, access, db, renders, ct) });
        });

        ws.MapGet("/presenter", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, RenderService renders,
            IOptions<MediaOptions> media, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var p = await db.BrandProfiles.AsNoTracking().SingleOrDefaultAsync(b => b.WorkspaceId == access.Workspace.Id, ct);
            return Results.Ok(ToDto(p, access, renders, media.Value));
        });

        ws.MapPut("/presenter", async (string slug, PresenterInput input, ClaimsPrincipal principal, SignalDeskDbContext db,
            RenderService renders, IOptions<MediaOptions> media, IActivityLogger activity, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditPresenter(access.Role)) return WorkspaceAccess.Forbidden("Your role cannot change the presenter.");

            var voice = (input.VoiceId ?? "").Trim();
            var clips = (input.BaseClips ?? []).Select(c => Path.GetFileName((c ?? "").Trim())).Where(c => c.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var rules = (input.Pronunciations ?? []).Select(r => (r ?? "").Trim()).Where(r => r.Length > 0).ToList();
            var errors = new Dictionary<string, string[]>();
            if (voice.Length > 80 || (voice.Length > 0 && !VoiceIdRegex().IsMatch(voice))) errors["voiceId"] = ["Paste the voice id from ElevenLabs (letters and digits)."];
            if (!Enum.TryParse<AvatarEngine>(input.AvatarEngine ?? "", ignoreCase: true, out var engine) || !Enum.IsDefined(engine))
                errors["avatarEngine"] = ["Use VoiceOnly or Lipsync."];
            if (clips.Count > 10) errors["baseClips"] = ["Use at most 10 base clips."];
            else if (clips.Any(c => !c.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))) errors["baseClips"] = ["Base clips are .mp4 files."];
            if (engine == AvatarEngine.Lipsync && access.Workspace.Kind == WorkspaceKind.Fictional)
                errors["avatarEngine"] = ["Fictional workspaces have no recorded presenter: use voice only."];
            var language = input.ShortLanguage is null ? null : input.ShortLanguage.Trim().ToLowerInvariant();
            if (language is not null && !ScriptTranslator.Languages.ContainsKey(language)) errors["shortLanguage"] = ["Use en, hi or kn."];
            var accent = input.AccentColor is null ? null : ComposeRules.NormaliseHex(input.AccentColor);
            if (input.AccentColor is not null && accent is null) errors["accentColor"] = ["Use a colour like #0F766E."];
            static string? Clean(string? v) => v?.Trim();
            var endTitle = Clean(input.EndTitle);
            var endSubtitle = Clean(input.EndSubtitle);
            var youTube = Clean(input.YouTubeHandle);
            var instagram = Clean(input.InstagramHandle);
            if (endTitle is { Length: > 40 }) errors["endTitle"] = ["Keep the end screen title under 40 characters."];
            if (endSubtitle is { Length: > 60 }) errors["endSubtitle"] = ["Keep the line under the title under 60 characters."];
            if (youTube is { Length: > 0 } && !HandleRegex().IsMatch(youTube)) errors["youTubeHandle"] = ["Like @narasimha-automation."];
            if (instagram is { Length: > 0 } && !HandleRegex().IsMatch(instagram)) errors["instagramHandle"] = ["Like @narasimha.automation."];
            if ((youTube is { Length: > 0 } || instagram is { Length: > 0 }) && access.Workspace.Kind == WorkspaceKind.Fictional)
                errors["youTubeHandle"] = ["Fictional workspaces don't show real channel handles."];
            var ruleProblems = MediaRules.ValidatePronunciations(rules);
            if (ruleProblems.Count > 0) errors["pronunciations"] = [.. ruleProblems];
            if (errors.Count > 0) return Results.ValidationProblem(errors, "Please fix the items below.");

            var p = await db.BrandProfiles.SingleOrDefaultAsync(b => b.WorkspaceId == access.Workspace.Id, ct);
            if (p is null) return Results.Problem("Save the brand profile first.", statusCode: StatusCodes.Status409Conflict);
            p.VoiceId = voice;
            p.AvatarEngine = engine;
            p.BaseClips = clips;
            p.Pronunciations = rules;
            if (language is not null) p.ShortLanguage = language;
            if (accent is not null) p.AccentColor = accent;
            if (endTitle is not null) p.EndTitle = endTitle;
            if (endSubtitle is not null) p.EndSubtitle = endSubtitle;
            if (youTube is not null) p.YouTubeHandle = youTube;
            if (instagram is not null) p.InstagramHandle = instagram;
            p.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            p.UpdatedBy = principal.UserId();
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.PresenterSaved,
                new { engine = engine.ToString(), clips = clips.Count, pronunciations = rules.Count }, http.TraceIdentifier, ct);
            return Results.Ok(ToDto(p, access, renders, media.Value));
        });
    }

    private static async Task<RenderListDto> ListAsync(Guid packId, WorkspaceMembership access, SignalDeskDbContext db, RenderService renders,
        CancellationToken ct)
    {
        var rows = await db.Renders.AsNoTracking().Include(r => r.Assets).Where(r => r.PackId == packId)
            .OrderByDescending(r => r.CreatedAt).Take(10).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var costs = await db.CostEntries.AsNoTracking().Where(c => c.RenderId != null && ids.Contains(c.RenderId.Value))
            .OrderBy(c => c.CreatedAt).ToListAsync(ct);
        var profile = await db.BrandProfiles.AsNoTracking().SingleOrDefaultAsync(b => b.WorkspaceId == access.Workspace.Id, ct);
        var all = await db.CostEntries.AsNoTracking().Where(c => c.PackId == packId && c.Provider == "elevenlabs").ToListAsync(ct);
        var compositions = await db.Compositions.AsNoTracking().Where(c => c.PackId == packId)
            .OrderByDescending(c => c.CreatedAt).Take(10).ToListAsync(ct);

        var list = rows.Select(r =>
        {
            var mine = costs.Where(c => c.RenderId == r.Id).ToList();
            return new RenderDto(r.Id, r.Status.ToString(), r.Step, r.Engine.ToString(), r.VoiceId, r.BaseClip, r.DraftVersion, r.Error,
                r.CreatedAt, r.StartedAt, r.FinishedAt, r.MeasuredCredits, mine.Sum(c => c.Credits), mine.Sum(c => c.EstimatedUsd),
                r.Assets.OrderBy(a => PartOrder(a.Part)).ThenBy(a => a.Kind).Select(a => new AssetDto(a.Part, a.Kind, a.Url, a.DurationSeconds, a.Bytes)).ToList(),
                mine.Select(c => new CostDto(c.Item, c.Units, c.Unit, c.Credits, c.EstimatedUsd)).ToList());
        }).ToList();
        return new RenderListDto(list, RoleRules.CanRender(access.Role), renders.Problem(profile),
            (profile?.AvatarEngine ?? AvatarEngine.VoiceOnly).ToString(), all.Sum(c => c.Credits), all.Sum(c => c.EstimatedUsd),
            compositions.Select(c => new CompositionDto(c.Id, c.RenderId, c.Status.ToString(), c.Step, c.Error, c.Url, c.ThumbnailUrl,
                c.DurationSeconds, c.Bytes, c.Music, c.DraftVersion, c.EncodeSeconds, c.CreatedAt, c.FinishedAt)).ToList(),
            RoleRules.CanEditDrafts(access.Role));
    }

    private static int PartOrder(string part) => part switch { "hook" => 0, "body" => 1, _ => 2 };

    private static PresenterDto ToDto(BrandProfile? p, WorkspaceMembership access, RenderService renders, MediaOptions media)
    {
        var available = Directory.Exists(media.BaseClipsPath)
            ? Directory.GetFiles(media.BaseClipsPath, "*.mp4").Select(f => Path.GetFileName(f)).Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        return new PresenterDto(p?.VoiceId ?? "", (p?.AvatarEngine ?? AvatarEngine.VoiceOnly).ToString(), p?.BaseClips ?? [], p?.Pronunciations ?? [],
            available, RoleRules.CanEditPresenter(access.Role), renders.Problem(p), access.Workspace.Kind == WorkspaceKind.Fictional,
            p?.ShortLanguage ?? "en", ComposeRules.NormaliseHex(p?.AccentColor) ?? "#0F766E",
            p?.EndTitle ?? "", p?.EndSubtitle ?? "", p?.YouTubeHandle ?? "", p?.InstagramHandle ?? "");
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex VoiceIdRegex();

    [GeneratedRegex(@"^@[A-Za-z0-9._-]{2,40}$")]
    private static partial Regex HandleRegex();
}
