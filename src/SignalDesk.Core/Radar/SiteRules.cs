namespace SignalDesk.Core.Radar;

/// <summary>Day 12: which websites a workspace may use. A rule for "example.com" covers its subdomains too.</summary>
public static class SiteRules
{
    public const int Max = 50;

    /// <summary>"https://www.Example.com/news" becomes "example.com"; null when there is no site in it.</summary>
    public static string? Clean(string? raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0) return null;
        if (!Uri.TryCreate(s.Contains("://", StringComparison.Ordinal) ? s : "https://" + s, UriKind.Absolute, out var u)) return null;
        var host = u.IdnHost.StartsWith("www.", StringComparison.Ordinal) ? u.IdnHost[4..] : u.IdnHost;
        return u.HostNameType == UriHostNameType.Dns && host.Contains('.') && host.Length <= 100 ? host : null;
    }

    public static bool Allows(string url, IReadOnlyCollection<string> allowed, IReadOnlyCollection<string> blocked)
    {
        if (allowed.Count == 0 && blocked.Count == 0) return true;
        if (Clean(url) is not { } host) return false;
        bool In(IReadOnlyCollection<string> sites) => sites.Any(s => host == s || host.EndsWith("." + s, StringComparison.Ordinal));
        return !In(blocked) && (allowed.Count == 0 || In(allowed));
    }
}
