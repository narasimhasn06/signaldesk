using System.Text;

namespace SignalDesk.Core.Radar;

/// <summary>
/// Turns the many spellings of one link into one: https, lower-case host without "www.", no fragment,
/// no default port, no trailing slash, no tracking parameters, the other parameters sorted.
/// Two news items with the same canonical URL are the same story.
/// </summary>
public static class UrlCanonicalizer
{
    private static readonly HashSet<string> TrackingKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "dclid", "gbraid", "wbraid", "msclkid", "yclid", "mc_cid", "mc_eid", "igshid", "si",
        "_hsenc", "_hsmi", "mkt_tok", "ref", "ref_src", "ref_url", "cmpid", "ncid", "sr_share", "s_cid", "spm",
        "trk", "trkcampaign", "guccounter", "guce_referrer", "guce_referrer_sig", "oly_anon_id", "oly_enc_id",
        "vero_id", "__s", "rss", "feed", "taid", "smid", "smtyp",
    };

    public static bool IsTrackingKey(string key) =>
        key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || TrackingKeys.Contains(key);

    /// <summary>The canonical form, or null when the text is not an absolute http(s) link.</summary>
    public static string? Canonicalize(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrEmpty(uri.Host)) return null;

        var host = uri.Host.ToLowerInvariant().TrimEnd('.');
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];

        var path = uri.AbsolutePath;
        if (path.Length > 1) path = path.TrimEnd('/');
        if (path.Length == 0) path = "/";

        var pairs = new List<(string Key, string Raw)>();
        var query = uri.Query.TrimStart('?');
        if (query.Length > 0)
        {
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                var key = Uri.UnescapeDataString(eq < 0 ? part : part[..eq]);
                if (key.Length == 0 || IsTrackingKey(key)) continue;
                pairs.Add((key, part));
            }
        }

        var sb = new StringBuilder("https://").Append(host);
        if (!uri.IsDefaultPort && uri.Port is not 80 and not 443) sb.Append(':').Append(uri.Port);
        sb.Append(path);
        if (pairs.Count > 0)
        {
            sb.Append('?').AppendJoin('&', pairs
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .ThenBy(p => p.Raw, StringComparer.Ordinal)
                .Select(p => p.Raw));
        }
        return sb.ToString();
    }

    /// <summary>The host part of a canonical URL, e.g. "openai.com".</summary>
    public static string HostOf(string canonicalUrl) =>
        Uri.TryCreate(canonicalUrl, UriKind.Absolute, out var u) ? u.Host : "";
}
