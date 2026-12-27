using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Channels;

/// <summary>
/// Day 9, "Connect YouTube": the owner of a real workspace signs in with the Google account that owns the channel. Google
/// calls back with a code; the refresh token is stored encrypted with the channel id and name. Each upload trades the
/// refresh token for a one-hour access token. Disconnect also revokes the token at Google.
/// </summary>
public sealed class YouTubeConnector(SignalDeskDbContext db, YouTubeClient youTube, TokenProtector protector,
    IActivityLogger activity, TimeProvider clock, ILogger<YouTubeConnector> log)
{
    public const string Channel = "youtube";
    /// <summary>In Testing, Google's sign-in lasts 7 days, so the warning starts on the last day.</summary>
    public static readonly TimeSpan WarnBefore = TimeSpan.FromDays(1);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public string? CannotConnect(Workspace w)
    {
        if (w.Kind == WorkspaceKind.Fictional) return "Fictional workspaces never connect real accounts.";
        if (w.PermissionLevel == PermissionLevel.L1) return "This workspace is drafts only (permission L1).";
        if (!youTube.IsConfigured) return "Set GOOGLE_CLIENT_ID and GOOGLE_CLIENT_SECRET in .env, then restart the API.";
        return null;
    }

    public string StartUrl(Workspace w, Guid userId) =>
        youTube.AuthorizeUrl(protector.ProtectState($"{w.Id:N}|{userId:N}|{Guid.NewGuid():N}", LinkedInConnector.StateLifetime));

    public async Task<ConnectResult> CompleteAsync(string? code, string? state, string? error, string? requestId, CancellationToken ct)
    {
        var payload = string.IsNullOrEmpty(state) ? null : protector.UnprotectState(state);
        var parts = payload?.Split('|');
        if (parts is not { Length: 3 } || !Guid.TryParseExact(parts[0], "N", out var workspaceId) || !Guid.TryParseExact(parts[1], "N", out var userId))
            return new(false, null, "The sign-in link expired or was not started from SignalDesk. Click Connect YouTube again.");

        var workspace = await db.Workspaces.SingleOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null) return new(false, null, "Workspace not found.");
        if (!string.IsNullOrEmpty(error))
            return new(false, workspace.Slug, error == "access_denied" ? "You cancelled the Google sign-in. Nothing was connected." : $"Google said: {error}. Nothing was connected.");
        if (string.IsNullOrEmpty(code)) return new(false, workspace.Slug, "Google returned no code. Click Connect YouTube again.");
        var role = await db.WorkspaceMembers.Where(m => m.WorkspaceId == workspaceId && m.UserId == userId).Select(m => (Role?)m.Role).SingleOrDefaultAsync(ct);
        if (role is null || !RoleRules.CanConnectChannels(role.Value)) return new(false, workspace.Slug, "Only the workspace owner can connect YouTube.");
        var why = CannotConnect(workspace);
        if (why is not null) return new(false, workspace.Slug, why);

        GoogleTokens tokens;
        YouTubeChannel channel;
        try
        {
            tokens = await youTube.ExchangeCodeAsync(code, ct);
            if (string.IsNullOrEmpty(tokens.RefreshToken))
                return new(false, workspace.Slug, "Google sent no refresh token. Remove SignalDesk at myaccount.google.com/connections, then connect again.");
            if (!tokens.Scope.Contains("youtube.upload", StringComparison.Ordinal))
                return new(false, workspace.Slug, "The upload permission was not granted. Connect again and tick \"Manage your YouTube videos\" on Google's page.");
            channel = await youTube.GetChannelAsync(tokens.AccessToken, ct);
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning("YouTube connect failed for {Workspace}: {Message}", workspace.Slug, ex.Message);
            return new(false, workspace.Slug, ex.Message);
        }

        // Each channel belongs to one workspace, so a video can never go to the other one by mistake.
        if (await db.ChannelConnections.Where(c => c.Channel == Channel && c.AccountId == channel.Id && c.WorkspaceId != workspaceId)
                .Join(db.Workspaces, c => c.WorkspaceId, w => w.Id, (_, w) => w.Name).FirstOrDefaultAsync(ct) is { } other)
            return new(false, workspace.Slug, $"{channel.Title} is already connected to {other}. Connect again and choose the Google account and channel of {workspace.Name}.");

        var now = Now;
        var days = youTube.Options.RefreshTokenDays;
        var row = await db.ChannelConnections.SingleOrDefaultAsync(c => c.WorkspaceId == workspaceId && c.Channel == Channel, ct);
        if (row is null) db.ChannelConnections.Add(row = new ChannelConnection { WorkspaceId = workspaceId, Channel = Channel });
        row.AccountId = channel.Id;
        row.AccountName = channel.Handle is { Length: > 0 } h ? $"{channel.Title} ({h})" : channel.Title;
        row.ProtectedToken = protector.Protect(tokens.RefreshToken);
        row.Scopes = tokens.Scope.Length > 300 ? tokens.Scope[..300] : tokens.Scope;
        row.ExpiresAt = days > 0 ? now.AddDays(days) : now.AddYears(10);
        row.ConnectedAt = now;
        row.ConnectedBy = userId.ToString();
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(workspaceId, userId.ToString(), ActivityActions.ChannelConnected,
            new { channel = Channel, account = row.AccountName, channelId = channel.Id, expiresAt = row.ExpiresAt }, requestId, ct);
        return new(true, workspace.Slug, $"YouTube connected: {row.AccountName}.");
    }

    public async Task<ChannelState> StateAsync(Workspace w, CancellationToken ct)
    {
        var row = await db.ChannelConnections.AsNoTracking().SingleOrDefaultAsync(c => c.WorkspaceId == w.Id && c.Channel == Channel, ct);
        var why = CannotConnect(w);
        return row is null
            ? new(Channel, false, null, null, false, false, null, why is null, why)
            : new(Channel, true, row.AccountName, row.ExpiresAt, PublishRules.ExpiresSoon(row.ExpiresAt, Now, WarnBefore), row.ExpiresAt <= Now,
                row.ConnectedAt, why is null, why);
    }

    /// <summary>A one-hour access token for this workspace's channel. Throws YouTubeAuthException when the owner must reconnect.</summary>
    public async Task<(ChannelConnection Row, string AccessToken)> AccessAsync(Guid workspaceId, CancellationToken ct)
    {
        var row = await db.ChannelConnections.SingleOrDefaultAsync(c => c.WorkspaceId == workspaceId && c.Channel == Channel, ct)
            ?? throw new YouTubeAuthException("YouTube is not connected: connect it in Settings.");
        if (row.ExpiresAt <= Now) throw new YouTubeAuthException("The YouTube connection has expired (7 days while the Google app is in Testing): reconnect it in Settings.");
        string refresh;
        try { refresh = protector.Unprotect(row.ProtectedToken); }
        catch (CryptographicException) { throw new YouTubeAuthException("The stored YouTube sign-in can't be read any more: reconnect YouTube in Settings."); }
        return (row, await youTube.RefreshAsync(refresh, ct));
    }

    /// <summary>YouTube's developer policies: numbers read with the owner's permission go when that permission goes.</summary>
    public async Task<int> ForgetNumbersAsync(Guid workspaceId, CancellationToken ct) =>
        await db.MetricReadings.Where(m => m.WorkspaceId == workspaceId
            && db.Publications.Any(p => p.Id == m.PublicationId && p.Channel == ContentChannel.YouTube)).ExecuteDeleteAsync(ct)
        + await db.FollowerReadings.Where(f => f.WorkspaceId == workspaceId && f.Channel == ContentChannel.YouTube).ExecuteDeleteAsync(ct);

    public async Task<bool> DisconnectAsync(Workspace w, string actor, string? requestId, CancellationToken ct)
    {
        var row = await db.ChannelConnections.SingleOrDefaultAsync(c => c.WorkspaceId == w.Id && c.Channel == Channel, ct);
        if (row is null) return false;
        var revoked = false;
        try { revoked = await youTube.RevokeAsync(protector.Unprotect(row.ProtectedToken), ct); }
        catch (Exception ex) when (ex is HttpRequestException or CryptographicException or TaskCanceledException)
        {
            log.LogWarning("YouTube token revoke failed for {Workspace}: {Message}", w.Slug, ex.Message);
        }
        db.ChannelConnections.Remove(row);
        await db.SaveChangesAsync(ct);
        await ForgetNumbersAsync(w.Id, ct);
        await activity.LogAsync(w.Id, actor, ActivityActions.ChannelDisconnected, new { channel = Channel, revokedAtGoogle = revoked }, requestId, ct);
        return true;
    }
}
