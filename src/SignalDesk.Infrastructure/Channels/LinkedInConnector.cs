using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Channels;

public sealed record ConnectResult(bool Ok, string? WorkspaceSlug, string Message);

/// <summary>A workspace's channel as the web page sees it. Never carries the token.</summary>
public sealed record ChannelState(string Channel, bool Connected, string? AccountName, DateTime? ExpiresAt, bool ExpiresSoon, bool Expired,
    DateTime? ConnectedAt, bool CanConnect, string? Reason);

/// <summary>
/// "Connect LinkedIn": the owner of a real workspace signs in on LinkedIn, LinkedIn calls back with a code, and the
/// member's token (about 60 days) is stored encrypted together with the member URN that posts are authored by.
/// </summary>
public sealed class LinkedInConnector(SignalDeskDbContext db, LinkedInClient linkedIn, TokenProtector protector,
    IActivityLogger activity, TimeProvider clock, ILogger<LinkedInConnector> log)
{
    public const string Channel = "linkedin";
    public static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(15);

    /// <summary>Why this workspace can't connect LinkedIn, or null when it can.</summary>
    public string? CannotConnect(Workspace w)
    {
        if (w.Kind == WorkspaceKind.Fictional) return "Fictional workspaces never connect real accounts.";
        if (w.PermissionLevel == PermissionLevel.L1) return "This workspace is drafts only (permission L1).";
        if (!linkedIn.IsConfigured) return "Set LINKEDIN_CLIENT_ID and LINKEDIN_CLIENT_SECRET in .env, then restart the API.";
        return null;
    }

    public string StartUrl(Workspace w, Guid userId)
    {
        var state = protector.ProtectState($"{w.Id:N}|{userId:N}|{Guid.NewGuid():N}", StateLifetime);
        return linkedIn.AuthorizeUrl(state);
    }

    public async Task<ConnectResult> CompleteAsync(string? code, string? state, string? error, string? requestId, CancellationToken ct)
    {
        var payload = string.IsNullOrEmpty(state) ? null : protector.UnprotectState(state);
        var parts = payload?.Split('|');
        if (parts is not { Length: 3 } || !Guid.TryParseExact(parts[0], "N", out var workspaceId) || !Guid.TryParseExact(parts[1], "N", out var userId))
            return new(false, null, "The sign-in link expired or was not started from SignalDesk. Click Connect LinkedIn again.");

        var workspace = await db.Workspaces.SingleOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null) return new(false, null, "Workspace not found.");
        if (!string.IsNullOrEmpty(error)) return new(false, workspace.Slug, $"LinkedIn said: {error}. Nothing was connected.");
        if (string.IsNullOrEmpty(code)) return new(false, workspace.Slug, "LinkedIn returned no code. Click Connect LinkedIn again.");
        var role = await db.WorkspaceMembers.Where(m => m.WorkspaceId == workspaceId && m.UserId == userId).Select(m => (Role?)m.Role).SingleOrDefaultAsync(ct);
        if (role is null || !RoleRules.CanConnectChannels(role.Value)) return new(false, workspace.Slug, "Only the workspace owner can connect LinkedIn.");
        var why = CannotConnect(workspace);
        if (why is not null) return new(false, workspace.Slug, why);

        LinkedInToken token;
        LinkedInMember member;
        try
        {
            token = await linkedIn.ExchangeCodeAsync(code, ct);
            member = await linkedIn.GetMemberAsync(token.AccessToken, ct);
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning("LinkedIn connect failed for {Workspace}: {Message}", workspace.Slug, ex.Message);
            return new(false, workspace.Slug, ex.Message);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var row = await db.ChannelConnections.SingleOrDefaultAsync(c => c.WorkspaceId == workspaceId && c.Channel == Channel, ct);
        if (row is null) db.ChannelConnections.Add(row = new ChannelConnection { WorkspaceId = workspaceId, Channel = Channel });
        row.AccountId = member.Urn;
        row.AccountName = member.Name;
        row.ProtectedToken = protector.Protect(token.AccessToken);
        row.Scopes = token.Scope;
        row.ExpiresAt = now.AddSeconds(token.ExpiresInSeconds);
        row.ConnectedAt = now;
        row.ConnectedBy = userId.ToString();
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(workspaceId, userId.ToString(), ActivityActions.ChannelConnected,
            new { channel = Channel, account = member.Name, expiresAt = row.ExpiresAt }, requestId, ct);
        return new(true, workspace.Slug, $"LinkedIn connected as {member.Name}.");
    }

    public async Task<ChannelState> StateAsync(Workspace w, CancellationToken ct)
    {
        var row = await db.ChannelConnections.AsNoTracking().SingleOrDefaultAsync(c => c.WorkspaceId == w.Id && c.Channel == Channel, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var why = CannotConnect(w);
        return row is null
            ? new(Channel, false, null, null, false, false, null, why is null, why)
            : new(Channel, true, row.AccountName, row.ExpiresAt, PublishRules.ExpiresSoon(row.ExpiresAt, now), row.ExpiresAt <= now,
                row.ConnectedAt, why is null, why);
    }

    public async Task<bool> DisconnectAsync(Workspace w, string actor, string? requestId, CancellationToken ct)
    {
        var row = await db.ChannelConnections.SingleOrDefaultAsync(c => c.WorkspaceId == w.Id && c.Channel == Channel, ct);
        if (row is null) return false;
        db.ChannelConnections.Remove(row);
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(w.Id, actor, ActivityActions.ChannelDisconnected, new { channel = Channel }, requestId, ct);
        return true;
    }
}
