using SignalDesk.Core.Domain;

namespace SignalDesk.Core.Content;

public enum PublishDecision
{
    /// <summary>Approve publishes to the channel.</summary>
    Publish,
    /// <summary>Approve is allowed but the pack stops at "ready to publish".</summary>
    ReadyOnly,
    /// <summary>Approve is refused until the drafts are fixed.</summary>
    Blocked,
}

public sealed record PublishCheck(PublishDecision Decision, string Reason);

/// <summary>Who and what may publish. The same answer for the web Approve button and Telegram's.</summary>
public static class PublishRules
{
    public static PublishCheck Check(WorkspaceKind kind, PermissionLevel level, int unsupportedClaims, IReadOnlyList<string> blocking,
        bool connected, bool tokenExpired, bool paused = false)
    {
        if (paused) return new(PublishDecision.Blocked, "Echo is paused in this workspace: resume it on the Echo page first.");
        if (unsupportedClaims > 0)
            return new(PublishDecision.Blocked, $"{unsupportedClaims} claim{(unsupportedClaims == 1 ? " has" : "s have")} no source: edit or remove {(unsupportedClaims == 1 ? "it" : "them")} first.");
        if (blocking.Count > 0) return new(PublishDecision.Blocked, string.Join(" ", blocking));
        if (level == PermissionLevel.L1)
            return new(PublishDecision.ReadyOnly, "This workspace is drafts only (permission L1): Echo never publishes here.");
        if (kind == WorkspaceKind.Fictional)
            return new(PublishDecision.ReadyOnly, "Fictional workspace: no real channel is connected, so the pack stops at ready to publish.");
        if (!connected)
            return new(PublishDecision.ReadyOnly, "LinkedIn is not connected yet: connect it in Settings, then publish.");
        if (tokenExpired)
            return new(PublishDecision.ReadyOnly, "The LinkedIn connection has expired: reconnect it in Settings, then publish.");
        // L2 (and L3, which auto-posts only low-risk content from Day 11) publish after the owner approves.
        return new(PublishDecision.Publish, "Approve publishes the LinkedIn post now.");
    }

    /// <summary>A connection is flagged a week before its token runs out.</summary>
    public static bool ExpiresSoon(DateTime expiresAt, DateTime now) => expiresAt > now && expiresAt - now <= TimeSpan.FromDays(7);

    /// <summary>Same, with a different warning window (YouTube in Testing mode lasts only 7 days, so it warns on the last day).</summary>
    public static bool ExpiresSoon(DateTime expiresAt, DateTime now, TimeSpan window) => expiresAt > now && expiresAt - now <= window;
}
