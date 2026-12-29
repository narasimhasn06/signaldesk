using System.Net;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SignalDesk.Api.Auth;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Echo;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Echo;
using SignalDesk.Infrastructure.Email;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Telegram;

namespace SignalDesk.Api.Endpoints;

public sealed record EchoChannelDto(string Channel, string Account);
public sealed record EchoSettingsDto(bool StandupEnabled, string StandupAt, bool ReportEnabled, string ReportEmail, IReadOnlyList<string> AutoPostTopics, bool TopicsEmailEnabled);
public sealed record EchoDto(string PermissionLevel, string Kind, string ReportsTo, string Timezone, DateTime? PausedAt, int HeldPosts, DateTime? WorkingSince,
    IReadOnlyList<EchoChannelDto> Channels, EchoSettingsDto? Settings, bool CanManage, bool TelegramReady, bool EmailReady, EchoKpis Kpis);
public sealed record EchoSettingsInput(string? PermissionLevel, bool StandupEnabled, string? StandupAt, bool ReportEnabled, string? ReportEmail, IReadOnlyList<string>? AutoPostTopics, bool TopicsEmailEnabled = true);
public sealed record EchoMessage(string Message, EchoDto Echo);

/// <summary>Day 11: Echo as a colleague: profile, stand-up, shift log, timesheet, pause and reports.</summary>
public static class EchoEndpoints
{
    public static void MapEchoEndpoints(this WebApplication app)
    {
        var ws = app.MapGroup("/api/workspaces/{slug}/echo");

        ws.MapGet("", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, EchoDesk desk, EchoReporter reporter, IEmailSender email, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            return access is null ? WorkspaceAccess.NotFound() : Results.Ok(await ToDtoAsync(access, db, desk, reporter, email, ct));
        });

        ws.MapGet("/standup", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, EchoDesk desk, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            return access is null ? WorkspaceAccess.NotFound() : Results.Ok(await desk.StandupAsync(access.Workspace, ct));
        });

        ws.MapGet("/log", async (string slug, string? date, ClaimsPrincipal principal, SignalDeskDbContext db, EchoDesk desk, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var day = DateOnly.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : desk.Today(access.Workspace);
            return Results.Ok(new { date = day, entries = await desk.LogAsync(access.Workspace, day, ct) });
        });

        ws.MapGet("/timesheet", async (string slug, string? week, ClaimsPrincipal principal, SignalDeskDbContext db, EchoDesk desk, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            var day = DateOnly.TryParse(week, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : desk.Today(access.Workspace);
            return Results.Ok(await desk.TimesheetAsync(access.Workspace, day, ct));
        });

        ws.MapPut("/settings", async (string slug, EchoSettingsInput input, ClaimsPrincipal principal, SignalDeskDbContext db, EchoDesk desk, EchoReporter reporter, IEmailSender email,
            IActivityLogger activity, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanManageEcho(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can change how Echo works.");

            var errors = new Dictionary<string, string[]>();
            var topics = (input.AutoPostTopics ?? []).Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var address = (input.ReportEmail ?? "").Trim();
            if (!LocalTime.TryTime(input.StandupAt, out _)) errors["standupAt"] = ["Use a time such as 18:00."];
            if (address.Length > 0 && !EchoReporter.ValidEmail(address)) errors["reportEmail"] = ["This doesn't look like an email address."];
            if (topics.Count > 20 || topics.Any(t => t.Length > 40)) errors["autoPostTopics"] = ["Use at most 20 topics of up to 40 characters."];
            if (!Enum.TryParse<PermissionLevel>(input.PermissionLevel, out var level) || !Enum.IsDefined(level)) errors["permissionLevel"] = ["Choose L1, L2 or L3."];
            else if (level == PermissionLevel.L3 && access.Workspace.Kind != WorkspaceKind.Real) errors["permissionLevel"] = ["A fictional workspace never publishes, so L3 has no use here."];
            else if (level == PermissionLevel.L3 && topics.Count == 0) errors["autoPostTopics"] = ["L3 needs at least one allowed topic."];
            if (errors.Count > 0) return Results.ValidationProblem(errors, "Please fix the items below.");

            var s = await db.EchoSettings.SingleOrDefaultAsync(x => x.WorkspaceId == access.Workspace.Id, ct);
            if (s is null) db.EchoSettings.Add(s = new EchoSettings { WorkspaceId = access.Workspace.Id });
            (s.TopicsEmailEnabled, s.StandupEnabled, s.StandupAt, s.ReportEnabled, s.ReportEmail, s.AutoPostTopics, s.UpdatedAt) =
                (input.TopicsEmailEnabled, input.StandupEnabled, input.StandupAt!.Trim(), input.ReportEnabled, address, topics, clock.GetUtcNow().UtcDateTime);
            var w = await db.Workspaces.SingleAsync(x => x.Id == access.Workspace.Id, ct);
            var before = w.PermissionLevel;
            w.PermissionLevel = level;
            await db.SaveChangesAsync(ct);
            await activity.LogAsync(w.Id, principal.UserId().ToString(), ActivityActions.EchoSettingsSaved,
                new { from = before.ToString(), to = level.ToString(), s.StandupEnabled, s.StandupAt, s.ReportEnabled, s.TopicsEmailEnabled, autoPostTopics = topics.Count }, http.TraceIdentifier, ct);
            return Results.Ok(new EchoMessage("Saved.", await ToDtoAsync(access with { Workspace = w }, db, desk, reporter, email, ct)));
        });

        ws.MapPost("/{action:regex(^(pause|resume)$)}", async (string slug, string action, ClaimsPrincipal principal, SignalDeskDbContext db, EchoDesk desk, EchoReporter reporter, IEmailSender email,
            TelegramClient telegram, ILoggerFactory logs, HttpContext http, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanManageEcho(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can pause or resume Echo.");
            var actor = principal.UserId().ToString();
            string message;
            var changed = true;
            if (action == "pause")
            {
                changed = await desk.PauseAsync(access.Workspace, actor, http.TraceIdentifier, ct);
                message = changed ? "Echo is paused: no morning shift, and nothing is published until you resume." : "Echo is already paused.";
            }
            else
            {
                var held = await desk.ResumeAsync(access.Workspace, actor, http.TraceIdentifier, ct);
                changed = held is not null;
                message = held switch { null => "Echo is not paused.", 0 => "Echo is back at work.", 1 => "Echo is back at work. 1 held post goes out within a minute.", _ => $"Echo is back at work. {held} held posts go out within a minute." };
            }
            if (changed && telegram.IsConfigured && access.Workspace.Kind == WorkspaceKind.Real)
            {
                try { await telegram.SendMessageAsync(telegram.OwnerChatId, $"{(action == "pause" ? "⏸" : "▶️")} <b>{WebUtility.HtmlEncode(access.Workspace.Name)}</b>: {WebUtility.HtmlEncode(message)}", null, ct); }
                catch (HttpRequestException ex) { logs.CreateLogger("SignalDesk.Echo").LogWarning("Pause note not sent: {Message}", ex.Message); }
            }
            return Results.Ok(new EchoMessage(message, await ToDtoAsync(access, db, desk, reporter, email, ct)));
        });

        ws.MapPost("/standup/send", async (string slug, ClaimsPrincipal principal, SignalDeskDbContext db, EchoReporter reporter, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanManageEcho(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can send the stand-up.");
            if (!reporter.TelegramReady) return Results.Problem("Telegram is not set up on this server.", statusCode: StatusCodes.Status409Conflict);
            try { await reporter.SendStandupAsync(access.Workspace, ct); }
            catch (HttpRequestException ex) { return Results.Problem($"Telegram didn't take it: {ex.Message}", statusCode: StatusCodes.Status502BadGateway); }
            return Results.Ok(new { message = "Sent to your Telegram." });
        });

        // Today's topics or the running week's report, to the address in the settings.
        ws.MapPost("/{what:regex(^(topics|report)$)}/test", async (string slug, string what, ClaimsPrincipal principal, SignalDeskDbContext db, EchoDesk desk, EchoReporter reporter, IEmailSender email, CancellationToken ct) =>
        {
            var access = await WorkspaceAccess.FindAsync(db, principal, slug, ct);
            if (access is null) return WorkspaceAccess.NotFound();
            if (!RoleRules.CanManageEcho(access.Role)) return WorkspaceAccess.Forbidden("Only the workspace owner can send this email.");
            var to = (await desk.SettingsAsync(access.Workspace.Id, ct)).ReportEmail;
            if (to.Length == 0) return Results.Problem("Save an email address first.", statusCode: StatusCodes.Status409Conflict);
            if (!email.IsReady) return Results.Problem("Email is not set up on this server: set Brevo__ApiKey and Brevo__From.", statusCode: StatusCodes.Status409Conflict);
            try
            {
                if (what == "topics") await reporter.SendTopicsAsync(access.Workspace, to, ct);
                else await reporter.SendWeeklyAsync(access.Workspace, LocalTime.Monday(desk.Today(access.Workspace)), to, test: true, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Net.Mail.SmtpException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return Results.Problem($"The email was not sent: {ex.Message}", statusCode: StatusCodes.Status502BadGateway);
            }
            return Results.Ok(new { message = what == "topics" ? $"Today's topics sent to {to}." : $"Test report sent to {to}." });
        });
    }

    private static async Task<EchoDto> ToDtoAsync(WorkspaceMembership access, SignalDeskDbContext db, EchoDesk desk, EchoReporter reporter, IEmailSender email, CancellationToken ct)
    {
        var w = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.Workspace.Id, ct);
        var owner = await db.WorkspaceMembers.Where(m => m.WorkspaceId == w.Id && m.Role == Role.Owner).OrderBy(m => m.CreatedAt).Select(m => m.User!.DisplayName).FirstOrDefaultAsync(ct);
        var channels = await db.ChannelConnections.AsNoTracking().Where(c => c.WorkspaceId == w.Id).OrderBy(c => c.Channel).Select(c => new EchoChannelDto(c.Channel, c.AccountName)).ToListAsync(ct);
        var first = await db.Shifts.Where(s => s.WorkspaceId == w.Id).MinAsync(s => (DateTime?)s.StartedAt, ct);
        var manage = RoleRules.CanManageEcho(access.Role);
        var s = await desk.SettingsAsync(w.Id, ct);
        return new EchoDto(w.PermissionLevel.ToString(), w.Kind.ToString(), owner ?? "the workspace owner", w.Timezone, w.PausedAt, w.PausedAt is null ? 0 : await desk.HeldAsync(w.Id, ct), first,
            channels, manage ? new EchoSettingsDto(s.StandupEnabled, s.StandupAt, s.ReportEnabled, s.ReportEmail, s.AutoPostTopics, s.TopicsEmailEnabled) : null, manage, reporter.TelegramReady, email.IsReady,
            await desk.KpisAsync(w, 30, ct));
    }
}
