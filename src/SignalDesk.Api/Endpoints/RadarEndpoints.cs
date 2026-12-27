using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Radar;
using SignalDesk.Infrastructure.Topics;

namespace SignalDesk.Api.Endpoints;

public sealed record ShiftDto(
    Guid Id, string Workspace, string Trigger, string StartedBy, DateTime StartedAt, DateTime? FinishedAt, string Status,
    int SourcesTotal, int SourcesFailed, int SourcesSkipped, int ItemsFetched, int ItemsFiltered, int ItemsNew, int ItemsMerged,
    IReadOnlyList<SourceRun> Sources, IReadOnlyDictionary<string, int> Filtered,
    // Day 4: what the topic step did after this shift (only on the answer to a run, not in the history).
    PipelineTopics? Topics = null);

public sealed record NewsItemDto(
    Guid Id, string Title, string Summary, string Url, DateTime PublishedAt, DateTime FirstSeenAt,
    IReadOnlyList<string> Sources, int MaxSourceWeight, string Origin);

public sealed record SourceDto(
    Guid Id, string Name, string Kind, string Category, string Url, int Weight, bool Enabled, bool RequireAiKeywords,
    DateTime? LastRunAt, string? LastStatus, string? LastError, int LastItemCount, int ConsecutiveFailures);

public sealed record SourcesDto(IReadOnlyList<SourceDto> Sources, bool CanEdit);

/// <summary>Adding a source: only RSS/Atom feeds can be added by hand.</summary>
public sealed record SourceInput(string? Name, string? Url, string? Category, int Weight = 3, bool RequireAiKeywords = false);

/// <summary>Changing a source; null fields stay as they are.</summary>
public sealed record SourceUpdate(string? Name, string? Url, string? Category, int? Weight, bool? Enabled, bool? RequireAiKeywords);

public static class RadarEndpoints
{
    public static void MapRadarEndpoints(this WebApplication app)
    {
        // n8n's scheduled start: no user, a shared key in the X-Echo-Key header. Runs every workspace, or ?workspace=slug.
        app.MapPost("/api/shifts/start", async (HttpContext http, string? workspace, SignalDeskDbContext db, ShiftRunner runner,
            MorningPipeline pipeline, ChannelHealth health, IActivityLogger activity, IOptions<RadarOptions> options, CancellationToken ct) =>
        {
            var key = options.Value.ShiftKey;
            if (string.IsNullOrWhiteSpace(key))
                return Results.Problem("The scheduled shift is switched off: set ECHO_SHIFT_KEY in .env.", statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!KeyMatches(http.Request.Headers[RadarOptions.ShiftKeyHeader].ToString(), key))
                return Results.Problem("Missing or wrong X-Echo-Key header.", statusCode: StatusCodes.Status401Unauthorized);

            var targets = await db.Workspaces.AsNoTracking()
                .Where(w => w.NewsShift && (workspace == null || w.Slug == workspace))
                .OrderBy(w => w.Name).ToListAsync(ct);
            if (targets.Count == 0) return Results.Problem(workspace is null ? "No workspace has a news shift." : $"No workspace '{workspace}' with a news shift.", statusCode: StatusCodes.Status404NotFound);
            // Day 11: a paused workspace has no morning shift. That is not a failure n8n should warn about.
            var paused = targets.Where(w => w.PausedAt is not null).Select(w => w.Slug).ToList();
            targets.RemoveAll(w => w.PausedAt is not null);
            if (targets.Count == 0) return Results.Ok(new { shifts = Array.Empty<ShiftDto>(), errors = Array.Empty<string>(), paused });

            var cache = runner.NewCache();
            var shifts = new List<ShiftDto>();
            var errors = new List<string>();
            foreach (var w in targets)
            {
                try
                {
                    var shift = await runner.RunAsync(w, ShiftTrigger.Schedule, "n8n", cache, ct);
                    await activity.LogAsync(w.Id, "echo", ActivityActions.ShiftRun,
                        new { shift.Id, status = shift.Status.ToString(), shift.ItemsNew, shift.SourcesFailed, trigger = "schedule" }, http.TraceIdentifier);
                    // Day 4: topics, and the cards to Telegram for workspaces that want them.
                    var topics = await pipeline.AfterShiftAsync(w, shift, sendToTelegram: true, http.TraceIdentifier, ct);
                    shifts.Add(ToDto(shift, w.Slug) with { Topics = topics });
                }
                catch (ShiftAlreadyRunningException ex)
                {
                    errors.Add(ex.Message);
                }
            }

            await health.RunSafelyAsync(ct);

            // n8n's error workflow fires on a non-2xx answer: only when no workspace got any news at all.
            var body = new { shifts, errors, paused };
            return shifts.Count > 0 && shifts.Any(s => s.Status != nameof(ShiftStatus.Failed))
                ? Results.Ok(body)
                : Results.Json(body, statusCode: StatusCodes.Status502BadGateway);
        }).AllowAnonymous();

        // Day 10: the laptop pushes its base clips and music to R2 for the deployed server (same X-Echo-Key as the shift).
        app.MapPost("/api/media/assets/push", async (HttpContext http, SignalDesk.Infrastructure.Media.MediaAssets assets,
            IOptions<RadarOptions> options, CancellationToken ct) =>
        {
            var key = options.Value.ShiftKey;
            if (string.IsNullOrWhiteSpace(key) || !KeyMatches(http.Request.Headers[RadarOptions.ShiftKeyHeader].ToString(), key))
                return Results.Problem("Missing or wrong X-Echo-Key header.", statusCode: StatusCodes.Status401Unauthorized);
            try
            {
                var r = await assets.PushAsync(ct);
                return Results.Ok(new { uploaded = r.Uploaded, megabytes = Math.Round(r.Bytes / 1048576.0, 1) });
            }
            catch (SignalDesk.Infrastructure.Media.ProviderException ex) { return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict); }
        }).AllowAnonymous();

        var ws = app.MapGroup("/api/workspaces/{slug}");

        // The owner starts a shift by hand (Today page). Takes up to a minute or two.
        ws.MapPost("/shifts", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, ShiftRunner runner,
            MorningPipeline pipeline, IActivityLogger activity, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanRunShift(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can start a shift.");
            if (!access.Workspace.NewsShift) return Results.Problem("This workspace has no news shift. Turn it on in Settings.", statusCode: StatusCodes.Status409Conflict);
            try
            {
                var shift = await runner.RunAsync(access.Workspace, ShiftTrigger.Manual, principal.UserId().ToString(), ct: ct);
                await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.ShiftRun,
                    new { shift.Id, status = shift.Status.ToString(), shift.ItemsNew, shift.SourcesFailed, trigger = "manual" }, http.TraceIdentifier);
                // A run by hand builds topics but sends nothing to Telegram (the Topics page has a Send button).
                var topics = await pipeline.AfterShiftAsync(access.Workspace, shift, sendToTelegram: false, http.TraceIdentifier, ct);
                return Results.Ok(ToDto(shift, slug) with { Topics = topics });
            }
            catch (ShiftAlreadyRunningException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
            }
        });

        ws.MapGet("/shifts", async (string slug, int? take, ClaimsPrincipal principal, SignalDeskDbContext db, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var rows = await db.Shifts.AsNoTracking()
                .Where(s => s.WorkspaceId == access.Workspace.Id)
                .OrderByDescending(s => s.StartedAt).Take(Math.Clamp(take ?? 10, 1, 50))
                .ToListAsync(ct);
            return Results.Ok(rows.Select(s => ToDto(s, slug)));
        });

        ws.MapGet("/news", async (string slug, DateTime? since, int? take, ClaimsPrincipal principal, SignalDeskDbContext db,
            TimeProvider clock, IOptions<RadarOptions> options, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var from = (since ?? clock.GetUtcNow().UtcDateTime.AddHours(-options.Value.MaxAgeHours)).ToUniversalTime();
            var rows = await db.NewsItems.AsNoTracking()
                .Where(n => n.WorkspaceId == access.Workspace.Id && n.PublishedAt >= from)
                .OrderByDescending(n => n.PublishedAt).Take(Math.Clamp(take ?? 200, 1, 500))
                .Select(n => new NewsItemDto(n.Id, n.Title, n.Summary, n.Url, n.PublishedAt, n.FirstSeenAt,
                    n.SourceNames, n.MaxSourceWeight, n.Origin.ToString()))
                .ToListAsync(ct);
            return Results.Ok(rows);
        });

        ws.MapGet("/sources", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var rows = await db.Sources.AsNoTracking().Where(s => s.WorkspaceId == access.Workspace.Id)
                .OrderBy(s => s.Category).ThenByDescending(s => s.Weight).ThenBy(s => s.Name).ToListAsync(ct);
            return Results.Ok(new SourcesDto(rows.Select(ToSourceDto).ToList(), RoleRules.CanEditSources(access.Role)));
        });

        ws.MapPost("/sources", async (string slug, SourceInput input, ClaimsPrincipal principal, SignalDeskDbContext db,
            IActivityLogger activity, HttpContext http, TimeProvider clock, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditSources(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can change news sources.");

            var errors = ValidateSource(input.Name, input.Url, input.Category, input.Weight, urlRequired: true, out var category);
            if (errors.Count > 0) return Results.ValidationProblem(errors, "Please fix the items below.");
            var name = input.Name!.Trim();
            if (await db.Sources.AnyAsync(s => s.WorkspaceId == access.Workspace.Id && s.Name == name, ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["A source with this name already exists."] });

            var source = new Source
            {
                WorkspaceId = access.Workspace.Id, Name = name, Kind = SourceKind.Rss, Category = category ?? SourceCategory.News,
                Url = input.Url!.Trim(), Weight = input.Weight, RequireAiKeywords = input.RequireAiKeywords, Enabled = true,
                CreatedAt = clock.GetUtcNow().UtcDateTime,
            };
            db.Sources.Add(source);
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.SourceAdded,
                new { source.Id, source.Name, source.Url }, http.TraceIdentifier);
            return Results.Ok(ToSourceDto(source));
        });

        ws.MapPut("/sources/{id:guid}", async (string slug, Guid id, SourceUpdate input, ClaimsPrincipal principal,
            SignalDeskDbContext db, IActivityLogger activity, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditSources(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can change news sources.");
            var source = await db.Sources.SingleOrDefaultAsync(s => s.Id == id && s.WorkspaceId == access.Workspace.Id, ct);
            if (source is null) return Results.Problem("Source not found.", statusCode: StatusCodes.Status404NotFound);

            var errors = ValidateSource(input.Name ?? source.Name, source.Kind == SourceKind.GroundedSearch ? null : input.Url ?? source.Url,
                input.Category, input.Weight ?? source.Weight, urlRequired: source.Kind != SourceKind.GroundedSearch, out var category);
            if (errors.Count > 0) return Results.ValidationProblem(errors, "Please fix the items below.");
            var name = (input.Name ?? source.Name).Trim();
            if (name != source.Name && await db.Sources.AnyAsync(s => s.WorkspaceId == access.Workspace.Id && s.Name == name && s.Id != id, ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["A source with this name already exists."] });

            source.Name = name;
            if (input.Url is not null && source.Kind != SourceKind.GroundedSearch) source.Url = input.Url.Trim();
            if (category is not null) source.Category = category.Value;
            if (input.Weight is not null) source.Weight = input.Weight.Value;
            if (input.Enabled is not null) source.Enabled = input.Enabled.Value;
            if (input.RequireAiKeywords is not null) source.RequireAiKeywords = input.RequireAiKeywords.Value;
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.SourceChanged,
                new { source.Id, source.Name, source.Enabled, source.Weight }, http.TraceIdentifier);
            return Results.Ok(ToSourceDto(source));
        });

        ws.MapDelete("/sources/{id:guid}", async (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db,
            IActivityLogger activity, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditSources(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can change news sources.");
            var source = await db.Sources.SingleOrDefaultAsync(s => s.Id == id && s.WorkspaceId == access.Workspace.Id, ct);
            if (source is null) return Results.Problem("Source not found.", statusCode: StatusCodes.Status404NotFound);
            db.Sources.Remove(source);
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.SourceDeleted,
                new { source.Id, source.Name }, http.TraceIdentifier);
            return Results.NoContent();
        });
    }

    /// <summary>Constant-time comparison, so the key can't be guessed from response times.</summary>
    public static bool KeyMatches(string given, string expected) =>
        given.Length > 0 && CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

    private static Dictionary<string, string[]> ValidateSource(string? name, string? url, string? category, int weight,
        bool urlRequired, out SourceCategory? parsedCategory)
    {
        var errors = new Dictionary<string, string[]>();
        parsedCategory = null;
        var n = (name ?? "").Trim();
        if (n.Length == 0) errors["name"] = ["Give the source a name."];
        else if (n.Length > 120) errors["name"] = ["Keep the name under 120 characters."];
        if (urlRequired)
        {
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp))
                errors["url"] = ["Use the full feed address, starting with https://"];
            else if (url!.Length > 1000) errors["url"] = ["The address is too long."];
        }
        if (weight is < 1 or > 5) errors["weight"] = ["Use a weight from 1 to 5."];
        if (category is not null)
        {
            if (Enum.TryParse<SourceCategory>(category, ignoreCase: true, out var c) && Enum.IsDefined(c)) parsedCategory = c;
            else errors["category"] = ["Use Vendor, News, Developer or Search."];
        }
        return errors;
    }

    private static ShiftDto ToDto(Shift s, string slug)
    {
        var details = ShiftDetails.Read(s.Details);
        return new ShiftDto(s.Id, slug, s.Trigger.ToString(), s.StartedBy, s.StartedAt, s.FinishedAt, s.Status.ToString(),
            s.SourcesTotal, s.SourcesFailed, s.SourcesSkipped, s.ItemsFetched, s.ItemsFiltered, s.ItemsNew, s.ItemsMerged,
            details.Sources, details.Filtered);
    }

    private static SourceDto ToSourceDto(Source s) => new(s.Id, s.Name, s.Kind.ToString(), s.Category.ToString(), s.Url, s.Weight,
        s.Enabled, s.RequireAiKeywords, s.LastRunAt, s.LastStatus, s.LastError, s.LastItemCount, s.ConsecutiveFailures);
}
