using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Metrics;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Metrics;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Topics;

namespace SignalDesk.Api.Endpoints;

public sealed record WeightReviewDto(DateTime At, IReadOnlyList<int> Before, IReadOnlyList<int> After, int Stories, string Reason);
public sealed record LearningDto(bool Enabled, IReadOnlyList<string> Factors, IReadOnlyList<int> Weights, IReadOnlyList<int>? OwnerWeights, int Stories, int Needed, IReadOnlyList<WeightReviewDto> Reviews);
public sealed record MetricsDto(MetricsOverview Overview, DateTime? LastReadAt, IReadOnlyList<string> Notes, LearningDto Learning, bool CanManage, string Timezone);
public sealed record MetricsMessage(string Message, MetricsDto Metrics);
public sealed record NumbersInput(long? Views, long? Likes, long? Comments, long? Shares);
public sealed record LearningInput(bool Enabled);
public sealed record PasteInput(string? Text);
public sealed record PasteResult(PastedNumbers Numbers, string? Warning);

/// <summary>Day 12: how the posts did, LinkedIn's numbers typed in by hand, and what Echo learned from it.</summary>
public static class MetricsEndpoints
{
    public static void MapMetricsEndpoints(this WebApplication app)
    {
        var ws = app.MapGroup("/api/workspaces/{slug}/metrics");

        ws.MapGet("", async (string slug, int? days, ClaimsPrincipal principal, SignalDeskDbContext db, MetricsDesk desk, WeightCoach coach, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            return access is null ? WorkspaceAccess.NotFound() : Results.Ok(await ToDtoAsync(access, days, db, desk, coach, ct));
        });

        ws.MapPost("/read", async (string slug, int? days, ClaimsPrincipal principal, SignalDeskDbContext db, MetricsDesk desk, WeightCoach coach, MetricsReader reader, TimeProvider clock,
            HttpContext http, CancellationToken ct) =>
        {
            var (access, no) = await OwnerAsync(db, principal, slug, ct);
            if (no is not null) return no;
            var last = await db.MetricsStates.Where(s => s.WorkspaceId == access!.Workspace.Id).Select(s => (DateTime?)s.LastReadAt).SingleOrDefaultAsync(ct);
            if (last is { } l && clock.GetUtcNow().UtcDateTime - l < TimeSpan.FromMinutes(1))
                return Results.Ok(new MetricsMessage("Read less than a minute ago.", await ToDtoAsync(access!, days, db, desk, coach, ct)));
            var run = await reader.ReadAsync(access!.Workspace, principal.UserId().ToString(), http.TraceIdentifier, ct);
            var message = run.Posts == 0 ? "No numbers to read yet: YouTube and Instagram posts show up here once they are public." : $"Read the numbers of {run.Posts} post{(run.Posts == 1 ? "" : "s")}.";
            return Results.Ok(new MetricsMessage(message, await ToDtoAsync(access, days, db, desk, coach, ct)));
        });

        ws.MapPost("/posts/{id:guid}", async (string slug, Guid id, int? days, NumbersInput input, ClaimsPrincipal principal, SignalDeskDbContext db, MetricsDesk desk, WeightCoach coach,
            IActivityLogger activity, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            var (access, no) = await OwnerAsync(db, principal, slug, ct);
            if (no is not null) return no;
            var p = await db.Publications.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.WorkspaceId == access!.Workspace.Id && x.Succeeded, ct);
            if (p is null) return Results.Problem("This post doesn't exist.", statusCode: StatusCodes.Status404NotFound);
            if (p.Channel != ContentChannel.LinkedIn) return Results.Problem("Echo reads this channel's numbers itself.", statusCode: StatusCodes.Status409Conflict);
            var errors = new Dictionary<string, string[]>();
            if (input.Views is null) errors["views"] = ["Type the impressions LinkedIn shows."];
            foreach (var (k, n) in new[] { ("views", input.Views), ("likes", input.Likes), ("comments", input.Comments), ("shares", input.Shares) })
                if (n is < 0 or > 1_000_000_000) errors[k] = ["Use a whole number from 0."];
            if (errors.Count > 0) return Results.ValidationProblem(errors, "Please fix the items below.");
            db.MetricReadings.Add(new MetricReading
            {
                WorkspaceId = p.WorkspaceId, PublicationId = p.Id, ReadAt = clock.GetUtcNow().UtcDateTime, Views = input.Views, Likes = input.Likes, Comments = input.Comments,
                Shares = input.Shares, By = principal.UserId().ToString(),
            });
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(p.WorkspaceId, principal.UserId().ToString(), ActivityActions.MetricsLogged, new { packId = p.PackId, input.Views }, http.TraceIdentifier, ct);
            return Results.Ok(new MetricsMessage("Saved.", await ToDtoAsync(access!, days, db, desk, coach, ct)));
        });

        // Reads the numbers out of the pasted analytics page. Nothing is saved: the owner checks them and saves the form.
        ws.MapPost("/posts/{id:guid}/paste", async (string slug, Guid id, PasteInput input, ClaimsPrincipal principal, SignalDeskDbContext db, CancellationToken ct) =>
        {
            var (access, no) = await OwnerAsync(db, principal, slug, ct);
            if (no is not null) return no;
            var p = await db.Publications.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.WorkspaceId == access!.Workspace.Id && x.Channel == ContentChannel.LinkedIn, ct);
            if (p is null) return Results.Problem("This post doesn't exist.", statusCode: StatusCodes.Status404NotFound);
            var text = input.Text ?? "";
            if (text.Length > LinkedInPaste.MaxLength) return Results.Problem("That is far more text than LinkedIn's page. Copy only the Post analytics page.", statusCode: StatusCodes.Status400BadRequest);
            var numbers = LinkedInPaste.Read(text);
            if (numbers.Empty) return Results.Problem("No numbers found in that text. On LinkedIn open the post, click “View analytics”, press Ctrl+A, then Ctrl+C, and paste here.", statusCode: StatusCodes.Status400BadRequest);
            // The analytics page starts with the post's first words: a different post is easy to paste by mistake.
            var body = await db.Drafts.AsNoTracking().Where(d => d.PackId == p.PackId && d.Channel == ContentChannel.LinkedIn).Select(d => d.Body).ToListAsync(ct);
            static string Flat(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var page = Flat(text);
            var known = body.Select(b => Flat(b.Split('\n')[0])).Where(b => b.Length >= 12).Select(b => b[..Math.Min(40, b.Length)]).ToList();
            var warning = known.Count == 0 || known.Any(k => page.Contains(k, StringComparison.OrdinalIgnoreCase)) ? null : "The text doesn't start like this post. Check that you copied the right one.";
            return Results.Ok(new PasteResult(numbers, warning));
        });

        ws.MapPost("/learning/{action:regex(^(review|reset)$)}", async (string slug, string action, int? days, ClaimsPrincipal principal, SignalDeskDbContext db, MetricsDesk desk, WeightCoach coach,
            IActivityLogger activity, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            var (access, no) = await OwnerAsync(db, principal, slug, ct);
            if (no is not null) return no;
            var actor = principal.UserId().ToString();
            string message;
            if (action == "review") message = (await coach.ReviewAsync(access!.Workspace, actor, http.TraceIdentifier, ct)).Reason;
            else
            {
                var s = await db.TopicSettings.SingleOrDefaultAsync(x => x.WorkspaceId == access!.Workspace.Id, ct);
                message = "These are your own weights already.";
                if (s?.OwnerWeights is { Count: 5 } mine)
                {
                    s.SetWeights(mine);
                    s.OwnerWeights = null;
                    s.UpdatedAt = clock.GetUtcNow().UtcDateTime;
                    await db.SaveChangesAsync(ct);
                    await activity.LogAsync(access!.Workspace.Id, actor, ActivityActions.WeightsReset, null, http.TraceIdentifier, ct);
                    message = "Your own weights are back.";
                }
            }
            return Results.Ok(new MetricsMessage(message, await ToDtoAsync(access!, days, db, desk, coach, ct)));
        });

        ws.MapPut("/learning", async (string slug, int? days, LearningInput input, ClaimsPrincipal principal, SignalDeskDbContext db, MetricsDesk desk, WeightCoach coach,
            IActivityLogger activity, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            var (access, no) = await OwnerAsync(db, principal, slug, ct);
            if (no is not null) return no;
            var s = await TopicBuilder.SettingsFor(db, access!.Workspace.Id, clock.GetUtcNow().UtcDateTime, ct);
            s.LearnWeights = input.Enabled;
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(access.Workspace.Id, principal.UserId().ToString(), ActivityActions.TopicSettingsSaved, new { learnWeights = input.Enabled }, http.TraceIdentifier, ct);
            return Results.Ok(new MetricsMessage(input.Enabled ? "Echo reviews the scoring every Monday." : "Echo leaves the scoring alone.", await ToDtoAsync(access, days, db, desk, coach, ct)));
        });
    }

    private static async Task<(WorkspaceMembership? Access, IResult? No)> OwnerAsync(SignalDeskDbContext db, ClaimsPrincipal principal, string slug, CancellationToken ct)
    {
        var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
        if (access is null) return (null, WorkspaceAccess.NotFound());
        return RoleRules.CanManageMetrics(access.Role) ? (access, null) : (access, WorkspaceAccess.Forbidden("Only the workspace owner can change the metrics."));
    }

    private static async Task<MetricsDto> ToDtoAsync(WorkspaceMembership access, int? days, SignalDeskDbContext db, MetricsDesk desk, WeightCoach coach, CancellationToken ct)
    {
        var w = access.Workspace;
        var state = await db.MetricsStates.AsNoTracking().SingleOrDefaultAsync(s => s.WorkspaceId == w.Id, ct);
        var s = await db.TopicSettings.AsNoTracking().SingleOrDefaultAsync(x => x.WorkspaceId == w.Id, ct) ?? new TopicSettings { WorkspaceId = w.Id };
        var reviews = await db.WeightReviews.AsNoTracking().Where(r => r.WorkspaceId == w.Id).OrderByDescending(r => r.At).Take(8)
            .Select(r => new WeightReviewDto(r.At, r.Before, r.After, r.Stories, r.Reason)).ToListAsync(ct);
        return new MetricsDto(await desk.OverviewAsync(w, days is 7 or 90 ? days.Value : 30, ct), state?.LastReadAt, state?.Notes ?? [],
            new LearningDto(s.LearnWeights, WeightLearning.Factors, s.Weights(), s.OwnerWeights, (await coach.StoriesAsync(w, ct)).Count, WeightLearning.MinStories, reviews),
            RoleRules.CanManageMetrics(access.Role), w.Timezone);
    }
}
