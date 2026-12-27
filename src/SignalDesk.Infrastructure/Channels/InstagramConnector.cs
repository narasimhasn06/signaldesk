using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Channels;

/// <summary>Day 13: an account the owner can choose. TakenBy = the workspace that already uses it.</summary>
public sealed record InstagramChoice(string Id, string Name, string? TakenBy);

/// <summary>
/// Day 10, "Connect Instagram". Meta gives new apps only "API setup with Unified login", where a business login
/// configuration issues a system-user access token that never expires; it lives in .env (INSTAGRAM_ACCESS_TOKEN) with the
/// IG user id. Connect checks that token against the account, then stores an encrypted copy with the @username for this
/// workspace, like the other channels. Disconnect forgets it here (the token itself is revoked in Meta Business settings).
/// </summary>
public sealed class InstagramConnector(SignalDeskDbContext db, InstagramClient instagram, TokenProtector protector,
    IActivityLogger activity, TimeProvider clock, ILogger<InstagramConnector> log)
{
    public const string Channel = "instagram";
    /// <summary>System-user tokens don't expire; the row still needs a date.</summary>
    public static readonly DateTime NeverExpires = new(2099, 12, 31, 0, 0, 0, DateTimeKind.Utc);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public string? CannotConnect(Workspace w)
    {
        if (w.Kind == WorkspaceKind.Fictional) return "Fictional workspaces never connect real accounts.";
        if (w.PermissionLevel == PermissionLevel.L1) return "This workspace is drafts only (permission L1).";
        if (!instagram.IsConfigured) return "Set INSTAGRAM_ACCESS_TOKEN and INSTAGRAM_USER_ID in .env, then restart the API.";
        return null;
    }

    /// <summary>Marks a connection whose token the owner typed in for this workspace, rather than the server's own.</summary>
    private const string OwnToken = "own_token";

    /// <summary>The accounts a token can use, with the workspace that already has each one. Empty token = the server's.</summary>
    public async Task<List<InstagramChoice>> ChoicesAsync(Workspace w, string? token, CancellationToken ct)
    {
        var t = string.IsNullOrWhiteSpace(token) ? instagram.Options.AccessToken.Trim() : token.Trim();
        var taken = await TakenAsync(w.Id, ct);
        var list = new List<InstagramChoice>();
        foreach (var id in await instagram.AssignedAccountsAsync(t, ct))
        {
            var a = await instagram.GetAccountAsync(t, id, ct);
            list.Add(new(a.Id, Name(a), taken.GetValueOrDefault(a.Id)));
        }
        return list;
    }

    private async Task<Dictionary<string, string>> TakenAsync(Guid workspaceId, CancellationToken ct) =>
        (await db.ChannelConnections.Where(c => c.Channel == Channel && c.WorkspaceId != workspaceId)
            .Join(db.Workspaces, c => c.WorkspaceId, x => x.Id, (c, x) => new { c.AccountId, x.Name }).ToListAsync(ct))
        .GroupBy(x => x.AccountId).ToDictionary(g => g.Key, g => g.First().Name);

    private static string Name(InstagramAccount a) => a.Username.Length > 0 ? "@" + a.Username : a.Name ?? a.Id;

    /// <summary>
    /// Without an account id: the account this workspace had, or the server's default one. Without a token: the server's, or for a
    /// reconnect the one typed in before.
    /// </summary>
    public async Task<ConnectResult> ConnectAsync(Workspace w, string? accountId, string? token, string actor, string? requestId, CancellationToken ct)
    {
        var why = CannotConnect(w);
        if (why is not null) return new(false, w.Slug, why);
        var o = instagram.Options;
        var row = await db.ChannelConnections.SingleOrDefaultAsync(c => c.WorkspaceId == w.Id && c.Channel == Channel, ct);
        var id = string.IsNullOrWhiteSpace(accountId) ? row?.AccountId ?? o.UserId.Trim() : accountId.Trim();
        if (id.Length is < 5 or > 25 || !id.All(char.IsAsciiDigit)) return new(false, w.Slug, "An Instagram account id has only digits, like 17841400000000000.");
        if ((await TakenAsync(w.Id, ct)).TryGetValue(id, out var other)) return new(false, w.Slug, $"That Instagram account is already connected to {other}. Choose the account of {w.Name}.");
        var typed = !string.IsNullOrWhiteSpace(token);
        var own = typed || row is not null && row.AccountId == id && row.Scopes.Contains(OwnToken, StringComparison.Ordinal);
        InstagramAccount account;
        string use;
        try
        {
            use = typed ? token!.Trim() : own ? protector.Unprotect(row!.ProtectedToken) : o.AccessToken.Trim();
            account = await instagram.GetAccountAsync(use, id, ct);
        }
        catch (CryptographicException) { return new(false, w.Slug, "The stored token can't be read any more. Disconnect, then connect again."); }
        catch (HttpRequestException ex)
        {
            log.LogWarning("Instagram connect failed for {Workspace}: {Message}", w.Slug, ex.Message);
            return new(false, w.Slug, ex.Message);
        }
        if (row is null) db.ChannelConnections.Add(row = new ChannelConnection { WorkspaceId = w.Id, Channel = Channel });
        row.AccountId = account.Id;
        row.AccountName = Name(account);
        row.ProtectedToken = protector.Protect(use);
        row.Scopes = "instagram_basic instagram_content_publish" + (own ? " " + OwnToken : "");
        row.ExpiresAt = NeverExpires;
        row.ConnectedAt = Now;
        row.ConnectedBy = actor;
        await db.SaveChangesAsync(ct);
        await activity.LogAsync(w.Id, actor, ActivityActions.ChannelConnected,
            new { channel = Channel, account = row.AccountName, igUserId = account.Id }, requestId, ct);
        return new(true, w.Slug, $"Instagram connected: {row.AccountName}.");
    }

    public async Task<ChannelState> StateAsync(Workspace w, CancellationToken ct)
    {
        var row = await db.ChannelConnections.AsNoTracking().SingleOrDefaultAsync(c => c.WorkspaceId == w.Id && c.Channel == Channel, ct);
        var why = CannotConnect(w);
        return row is null
            ? new(Channel, false, null, null, false, false, null, why is null, why)
            : new(Channel, true, row.AccountName, null, false, false, row.ConnectedAt, why is null, why);
    }

    /// <summary>The stored token and the IG user id. Throws InstagramAuthException when the owner must reconnect.</summary>
    public async Task<(ChannelConnection Row, string Token)> AccessAsync(Guid workspaceId, CancellationToken ct)
    {
        var row = await db.ChannelConnections.SingleOrDefaultAsync(c => c.WorkspaceId == workspaceId && c.Channel == Channel, ct)
            ?? throw new InstagramAuthException("Instagram is not connected: connect it in Settings.");
        try { return (row, protector.Unprotect(row.ProtectedToken)); }
        catch (CryptographicException) { throw new InstagramAuthException("The stored Instagram token can't be read any more: reconnect Instagram in Settings."); }
    }

    /// <summary>API posts in the last 24 hours and the allowance, read from Meta (for Settings).</summary>
    public async Task<InstagramLimit> LimitAsync(Guid workspaceId, CancellationToken ct)
    {
        var (row, token) = await AccessAsync(workspaceId, ct);
        return await instagram.PublishingLimitAsync(token, row.AccountId, ct);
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
