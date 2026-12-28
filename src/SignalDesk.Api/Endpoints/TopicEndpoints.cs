using SignalDesk.Core.Radar;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Topics;
using SignalDesk.Core.Trust;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;
using SignalDesk.Infrastructure.Topics;

namespace SignalDesk.Api.Endpoints;

public sealed record TopicDto(
    Guid Id, Guid ShiftId, int Rank, string Status, string Title, string WhatHappened, string WhyItMatters, string Angle,
    int Score, IReadOnlyList<ScorePart> Breakdown, IReadOnlyList<string> Links, IReadOnlyList<string> SourceNames, int ItemCount,
    DateTime NewestAt, DateTime BuiltAt, DateTime? SentAt, DateTime? DecidedAt, string? DecidedVia, string? DecidedByName,
    Guid? CombinedIntoId, int? Trust, IReadOnlyList<ScorePart> TrustBreakdown, FactSheetDto? FactSheet);

public sealed record FactDto(string Text, string Quote, string Site, string Url, bool OwnFigure, string SaidBy);

/// <summary>What Echo proved from the sources: only facts whose quote was found in the page.</summary>
public sealed record FactSheetDto(IReadOnlyList<FactDto> Facts, int Unproven, IReadOnlyList<string> Limits, IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> NotRead);

public sealed record TopicsDto(string? Date, IReadOnlyList<string> Dates, IReadOnlyList<TopicDto> Topics, bool CanDecide, bool CanBuild,
    bool TelegramReady);

public sealed record TopicSettingsDto(int WeightRecency, int WeightSources, int WeightDepth, int WeightFit, int WeightNovelty,
    int CardsPerBuild, bool SendToTelegram, IReadOnlyList<string> FocusKeywords, bool CanEdit, int MinTrust, int MinInterest, IReadOnlyList<string> BlockedSites, IReadOnlyList<string> AllowedSites);

public sealed record TopicSettingsInput(int WeightRecency, int WeightSources, int WeightDepth, int WeightFit, int WeightNovelty,
    int CardsPerBuild, bool SendToTelegram, IReadOnlyList<string>? FocusKeywords, int? MinTrust = null, int? MinInterest = null,
    IReadOnlyList<string>? BlockedSites = null, IReadOnlyList<string>? AllowedSites = null);

public sealed record CombineInput(Guid IntoId);

public static class TopicEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapTopicEndpoints(this WebApplication app)
    {
        var ws = app.MapGroup("/api/workspaces/{slug}");

        // The cards (and decided topics) of one day in the workspace's time zone; ?all=true adds the other candidates.
        ws.MapGet("/topics", async (string slug, string? date, bool? all, ClaimsPrincipal principal, SignalDeskDbContext db,
            TelegramClient telegram, TimeProvider clock, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var tz = access.Workspace.Timezone;
            var now = clock.GetUtcNow().UtcDateTime;

            var recent = await db.Topics.AsNoTracking()
                .Where(t => t.WorkspaceId == access.Workspace.Id && t.BuiltAt >= now.AddDays(-14))
                .Select(t => t.BuiltAt).Distinct().ToListAsync(ct);
            var dates = recent.Select(b => DateOnly.FromDateTime(TopicCards.Local(b, tz))).Distinct()
                .OrderByDescending(d => d).Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();

            var day = date is not null && DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d0) ? d0
                : dates.Count > 0 ? DateOnly.ParseExact(dates[0], "yyyy-MM-dd", CultureInfo.InvariantCulture)
                : DateOnly.FromDateTime(TopicCards.Local(now, tz));
            var (fromUtc, toUtc) = DayRange(day, tz);

            var query = db.Topics.AsNoTracking().Where(t => t.WorkspaceId == access.Workspace.Id && t.BuiltAt >= fromUtc && t.BuiltAt < toUtc);
            if (all != true) query = query.Where(t => t.Status != TopicStatus.Candidate);
            var rows = await query.OrderByDescending(t => t.BuiltAt).ThenBy(t => t.Rank).ToListAsync(ct);
            // The day's latest build, plus what was decided from earlier builds; older undecided cards are out of date.
            var latest = rows.Count > 0 ? rows[0].ShiftId : Guid.Empty;
            rows = rows.Where(t => t.ShiftId == latest || t.DecidedAt != null).ToList();
            var names = await Names(db, rows, ct);

            return Results.Ok(new TopicsDto(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), dates, rows.Select(t => ToDto(t, names)).ToList(),
                RoleRules.CanDecideTopics(access.Role), RoleRules.CanRunShift(access.Role), telegram.IsConfigured));
        });

        // Rebuild topics from the latest shift (e.g. after changing weights). Undecided topics of that shift are replaced.
        ws.MapPost("/topics/build", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, IServiceScopeFactory scopes, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanRunShift(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can rebuild topics.");
            var shift = await db.Shifts.AsNoTracking()
                .Where(s => s.WorkspaceId == access.Workspace.Id && s.Status != ShiftStatus.Running && s.Status != ShiftStatus.Failed)
                .OrderByDescending(s => s.StartedAt).FirstOrDefaultAsync(ct);
            if (shift is null) return Results.Problem("Run a shift first: there is no news to build topics from.", statusCode: StatusCodes.Status409Conflict);

            // Reading and writing go on when the browser's connection drops: half a rebuild would leave the day without cards.
            var (workspace, by, trace) = (access.Workspace, principal.UserId().ToString(), http.TraceIdentifier);
            var job = Task.Run(async () =>
            {
                using var scope = scopes.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<TopicBuilder>().BuildAsync(workspace, shift.Id, CancellationToken.None);
                await scope.ServiceProvider.GetRequiredService<IActivityLogger>().LogAsync(workspace.Id, by, ActivityActions.TopicsBuilt,
                    new { shiftId = shift.Id, result.NewsItems, result.Topics, cards = result.Cards.Count }, trace, CancellationToken.None);
                return new PipelineTopics(result.Topics, result.Cards.Count, 0, result.Notes);
            }, CancellationToken.None);
            // The hosting cuts a request off after about 100 seconds: a slow rebuild is answered before that and goes on.
            return await Task.WhenAny(job, Task.Delay(TimeSpan.FromSeconds(60), CancellationToken.None)) == job ? Results.Ok(await job)
                : Results.Json(new PipelineTopics(0, 0, 0, ["Echo is still reading and writing. Reload this page in a minute or two."]), statusCode: StatusCodes.Status202Accepted);
        });

        // Send the latest build's cards that are not on Telegram yet.
        ws.MapPost("/topics/send", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, TopicDecisions decisions,
            TelegramClient telegram, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanRunShift(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can send cards.");
            if (!telegram.IsConfigured)
                return Results.Problem("Telegram is not set up: TELEGRAM_BOT_TOKEN and TELEGRAM_OWNER_CHAT_ID in .env.", statusCode: StatusCodes.Status409Conflict);
            var latest = await db.Topics.Where(t => t.WorkspaceId == access.Workspace.Id).OrderByDescending(t => t.BuiltAt)
                .Select(t => (Guid?)t.ShiftId).FirstOrDefaultAsync(ct);
            if (latest is null) return Results.Problem("No topics yet: run a shift first.", statusCode: StatusCodes.Status409Conflict);
            var cards = await db.Topics.Where(t => t.ShiftId == latest && t.Status == TopicStatus.Card).ToListAsync(ct);
            var sent = await decisions.SendCardsAsync(access.Workspace, cards, http.TraceIdentifier, ct);
            return Results.Ok(new { sent });
        });

        ws.MapPost("/topics/{id:guid}/pick", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, TopicDecisions decisions,
            HttpContext http, CancellationToken ct) =>
            Decide(slug, id, principal, db, http, ct, (t, actor) => decisions.PickAsync(t, actor, "web", http.TraceIdentifier, ct)));

        ws.MapPost("/topics/{id:guid}/skip", (string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, TopicDecisions decisions,
            HttpContext http, CancellationToken ct) =>
            Decide(slug, id, principal, db, http, ct, (t, actor) => decisions.SkipAsync(t, actor, "web", http.TraceIdentifier, ct)));

        ws.MapPost("/topics/{id:guid}/combine", async (string slug, Guid id, CombineInput input, ClaimsPrincipal principal,
            SignalDeskDbContext db, TopicDecisions decisions, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanDecideTopics(access.Role)) return WorkspaceAccess.Forbidden("Your role cannot decide topics.");
            var from = await db.Topics.SingleOrDefaultAsync(t => t.Id == id && t.WorkspaceId == access.Workspace.Id, ct);
            var into = await db.Topics.SingleOrDefaultAsync(t => t.Id == input.IntoId && t.WorkspaceId == access.Workspace.Id, ct);
            if (from is null || into is null) return Results.Problem("Topic not found.", statusCode: StatusCodes.Status404NotFound);
            var result = await decisions.CombineAsync(from, into, principal.UserId().ToString(), "web", http.TraceIdentifier, ct);
            if (!result.Ok) return Results.Problem(result.Message, statusCode: StatusCodes.Status409Conflict);
            return Results.Ok(ToDto(into, await Names(db, [into], ct)));
        });

        ws.MapGet("/topic-settings", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var s = await TopicBuilder.SettingsFor(db, access.Workspace.Id, clock.GetUtcNow().UtcDateTime, ct);
            return Results.Ok(ToDto(s, RoleRules.CanEditTopicSettings(access.Role)));
        });

        ws.MapPut("/topic-settings", async (string slug, TopicSettingsInput input, ClaimsPrincipal principal, SignalDeskDbContext db,
            IActivityLogger activity, HttpContext http, TimeProvider clock, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanEditTopicSettings(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can change topic scoring.");

            var keywords = (input.FocusKeywords ?? []).Select(k => (k ?? "").Trim().ToLowerInvariant()).Where(k => k.Length > 0)
                .Distinct().ToList();
            var errors = new Dictionary<string, string[]>();
            int[] weights = [input.WeightRecency, input.WeightSources, input.WeightDepth, input.WeightFit, input.WeightNovelty];
            if (weights.Any(w => w is < 0 or > 100)) errors["weights"] = ["Each weight must be from 0 to 100."];
            else if (weights.Sum() != 100) errors["weights"] = [$"The five weights must add up to 100 (now {weights.Sum()})."];
            if (input.CardsPerBuild is < 1 or > 10) errors["cardsPerBuild"] = ["Use 1 to 10 cards."];
            if (input.MinTrust is < 50 or > 100) errors["minTrust"] = ["Use 50 to 100 for trust."];
            if (input.MinInterest is < 0 or > 100) errors["minInterest"] = ["Use 0 to 100 for interest."];
            if (keywords.Count > 30) errors["focusKeywords"] = ["Use at most 30 keywords."];
            if (keywords.Any(k => k.Length > 40)) errors["focusKeywords"] = ["Each keyword must be under 40 characters."];
            foreach (var (field, sites) in new[] { ("blockedSites", input.BlockedSites), ("allowedSites", input.AllowedSites) })
            {
                if (sites is null) continue;
                if (sites.FirstOrDefault(x => SiteRules.Clean(x) is null) is { } wrong) errors[field] = [$"\"{(wrong.Length > 60 ? wrong[..60] : wrong)}\" is not a website: write it like example.com."];
                else if (sites.Count > SiteRules.Max) errors[field] = [$"Use at most {SiteRules.Max} sites."];
            }
            if (errors.Count > 0) return Results.ValidationProblem(errors, "Please fix the items below.");

            var s = await TopicBuilder.SettingsFor(db, access.Workspace.Id, clock.GetUtcNow().UtcDateTime, ct);
            if (!s.Weights().SequenceEqual(weights)) s.OwnerWeights = null;   // Day 12: the owner's own choice is the new base
            s.WeightRecency = input.WeightRecency;
            s.WeightSources = input.WeightSources;
            s.WeightDepth = input.WeightDepth;
            s.WeightFit = input.WeightFit;
            s.WeightNovelty = input.WeightNovelty;
            s.CardsPerBuild = input.CardsPerBuild;
            s.SendToTelegram = input.SendToTelegram;
            s.FocusKeywords = keywords;
            if (input.BlockedSites is not null) s.BlockedSites = [.. input.BlockedSites.Select(x => SiteRules.Clean(x)!).Distinct()];
            if (input.AllowedSites is not null) s.AllowedSites = [.. input.AllowedSites.Select(x => SiteRules.Clean(x)!).Distinct()];
            s.MinTrust = input.MinTrust ?? s.MinTrust;
            s.MinInterest = input.MinInterest ?? s.MinInterest;
            s.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.TopicSettingsSaved,
                new { weights, s.CardsPerBuild, s.SendToTelegram, s.MinTrust, s.MinInterest, keywords = keywords.Count, blockedSites = s.BlockedSites.Count, allowedSites = s.AllowedSites.Count }, http.TraceIdentifier, ct);
            return Results.Ok(ToDto(s, canEdit: true));
        });

        // Telegram webhook (used once deployed; locally the API polls instead). Only calls carrying the secret are read.
        app.MapPost("/api/channels/hooks/telegram", async (HttpContext http, TelegramUpdateHandler handler,
            IOptions<TelegramOptions> telegram, ILoggerFactory logs, CancellationToken ct) =>
        {
            var secret = telegram.Value.WebhookSecret;
            if (string.IsNullOrWhiteSpace(secret))
                return Results.Problem("The Telegram webhook is not set up (TELEGRAM_WEBHOOK_SECRET).", statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!RadarEndpoints.KeyMatches(http.Request.Headers["X-Telegram-Bot-Api-Secret-Token"].ToString(), secret))
            {
                logs.CreateLogger("SignalDesk.Telegram").LogWarning("Telegram webhook call without the right secret from {Ip}", http.Connection.RemoteIpAddress);
                return Results.Problem("Missing or wrong secret token.", statusCode: StatusCodes.Status401Unauthorized);
            }
            JsonDocument update;
            try { update = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: ct); }
            catch (JsonException) { return Results.BadRequest(); }
            using (update)
            {
                var outcome = await handler.HandleAsync(update.RootElement, ct);
                return Results.Ok(new { outcome = outcome.ToString() });
            }
        }).AllowAnonymous();
    }

    private static async Task<IResult> Decide(string slug, Guid id, ClaimsPrincipal principal, SignalDeskDbContext db, HttpContext http,
        CancellationToken ct, Func<Topic, string, Task<DecisionResult>> act)
    {
        var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
        if (access is null) return WorkspaceAccess.NotFound();
        if (!RoleRules.CanDecideTopics(access.Role)) return WorkspaceAccess.Forbidden("Your role cannot decide topics.");
        var topic = await db.Topics.SingleOrDefaultAsync(t => t.Id == id && t.WorkspaceId == access.Workspace.Id, ct);
        if (topic is null) return Results.Problem("Topic not found.", statusCode: StatusCodes.Status404NotFound);
        var result = await act(topic, principal.UserId().ToString());
        if (!result.Ok) return Results.Problem(result.Message, statusCode: StatusCodes.Status409Conflict);
        return Results.Ok(ToDto(topic, await Names(db, [topic], ct)));
    }

    /// <summary>The workspace day as a UTC range (Asia/Kolkata: 18:30 the evening before to 18:30).</summary>
    private static (DateTime From, DateTime To) DayRange(DateOnly day, string tz)
    {
        var localStart = day.ToDateTime(TimeOnly.MinValue);
        var offset = TopicCards.Local(localStart, tz) - localStart;   // the zone's offset from UTC
        var from = DateTime.SpecifyKind(localStart - offset, DateTimeKind.Utc);
        return (from, from.AddDays(1));
    }

    private static async Task<Dictionary<string, string>> Names(SignalDeskDbContext db, IReadOnlyList<Topic> topics, CancellationToken ct)
    {
        var ids = topics.Select(t => t.DecidedBy).Where(d => d is not null && Guid.TryParse(d, out _)).Select(d => Guid.Parse(d!)).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id.ToString(), u => u.DisplayName, ct);
        return users;
    }

    private static TopicDto ToDto(Topic t, Dictionary<string, string> names)
    {
        static List<ScorePart> Parts(string json)
        {
            try { return JsonSerializer.Deserialize<List<ScorePart>>(json, Json) ?? []; }
            catch (JsonException) { return []; }
        }
        var by = t.DecidedBy is null ? null
            : t.DecidedBy.StartsWith("telegram:", StringComparison.Ordinal) ? "Owner (Telegram)"
            : names.GetValueOrDefault(t.DecidedBy) ?? "someone";
        return new TopicDto(t.Id, t.ShiftId, t.Rank, t.Status.ToString(), t.Title, t.WhatHappened, t.WhyItMatters, t.Angle, t.Score, Parts(t.Breakdown),
            t.Links, t.SourceNames, t.ItemCount, t.NewestAt, t.BuiltAt, t.SentAt, t.DecidedAt, t.DecidedVia, by, t.CombinedIntoId,
            t.Trust, Parts(t.TrustBreakdown), Sheet(t));
    }

    private static FactSheetDto? Sheet(Topic t)
    {
        if (ContentPackService.SheetOf(t) is not { } s) return null;
        var pages = s.Pages.ToDictionary(p => p.Number);
        return new FactSheetDto(s.Verified.Where(f => pages.ContainsKey(f.Page)).Select(f => new FactDto(f.Text, f.Quote, SiteRecord.Name(pages[f.Page].Site), pages[f.Page].Url, f.SelfReported, f.SaidBy)).ToList(),
            s.Facts.Count(f => !f.Verified), s.Limits, s.Conflicts, s.Pages.Where(p => !p.Read).Select(p => $"{p.Site}: {p.Note}").ToList());
    }

    private static TopicSettingsDto ToDto(TopicSettings s, bool canEdit) => new(s.WeightRecency, s.WeightSources, s.WeightDepth,
        s.WeightFit, s.WeightNovelty, s.CardsPerBuild, s.SendToTelegram, s.FocusKeywords, canEdit, s.MinTrust, s.MinInterest, s.BlockedSites, s.AllowedSites);
}
