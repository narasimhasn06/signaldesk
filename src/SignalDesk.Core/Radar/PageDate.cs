using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace SignalDesk.Core.Radar;

/// <summary>
/// When a page says it was published. A story found by search comes without a reliable date, and "found today" is not "published today":
/// on 28 Dec 2026 a report from 23 December was shown as one minute old. Looked for, in this order: the page's own date tags, its
/// structured data, a time element or a written date beside the headline, and a date in the address.
/// </summary>
public static partial class PageDate
{
    /// <summary>The date in UTC, or null when the page doesn't say. A day without a time counts as noon.</summary>
    public static DateTime? Find(string html, string url, DateTime nowUtc)
    {
        bool Real(DateTime? d) => d is { } x && x.Year >= 2000 && x <= nowUtc.AddDays(1);
        DateTime? First(IEnumerable<string> texts) => texts.Select(Parse).FirstOrDefault(Real);

        var found = First(Metas().Matches(html).Where(m => DateName().IsMatch(m.Value)).Select(m => Content().Match(m.Value).Groups["v"].Value))
            ?? First(Structured().Matches(html).Select(m => m.Groups["v"].Value));
        if (found is null)
        {
            var h1 = Heading().Match(html);
            var near = h1.Success ? html[Math.Max(0, h1.Index - 3000)..Math.Min(html.Length, h1.Index + h1.Length + 4000)] : "";
            found = First(Times().Matches(near).Select(m => m.Groups["v"].Value));
            if (found is null && h1.Success)
            {
                var before = Words(html[Math.Max(0, h1.Index - 3000)..h1.Index]);
                var after = Words(html[(h1.Index + h1.Length)..Math.Min(html.Length, h1.Index + h1.Length + 6000)]);
                // Right under the headline first, then right above it.
                found = First(Written().Matches(after.Length > 500 ? after[..500] : after).Select(m => m.Value))
                    ?? First(Written().Matches(before.Length > 300 ? before[^300..] : before).Select(m => m.Value).Reverse());
            }
        }
        found ??= InAddress().Match(url) is { Success: true } a ? First([$"{a.Groups["y"].Value}-{a.Groups["m"].Value}-{a.Groups["d"].Value}"]) : null;
        return Real(found) ? (found > nowUtc ? nowUtc : found) : null;
    }

    private static DateTime? Parse(string text)
    {
        var t = WebUtility.HtmlDecode(text).Trim().Replace("Sept", "Sep", StringComparison.OrdinalIgnoreCase).Replace(".,", ",", StringComparison.Ordinal);
        if (t.Contains(':', StringComparison.Ordinal)) return FeedParser.ParseDate(t);
        string[] days = ["yyyy-MM-dd", "yyyy-M-d", "yyyy/MM/dd", "yyyy/M/d", "yyyyMMdd", "MMMM d, yyyy", "MMM d, yyyy", "MMM. d, yyyy", "MMMM d yyyy", "MMM d yyyy", "d MMMM yyyy", "d MMM yyyy", "d MMMM, yyyy", "d MMM, yyyy"];
        return DateTime.TryParseExact(t, days, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AllowInnerWhite, out var d)
            ? d.AddHours(12) : null;
    }

    private static string Words(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(Junk().Replace(html, " "), " ")), " ");

    [GeneratedRegex(@"<meta\b[^>]{1,600}>", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Metas();
    [GeneratedRegex(@"\b(?:name|property|itemprop)\s*=\s*[""']?(?:article:published_time|og:published_time|og:article:published_time|datePublished|date|pubdate|publish[-_]?date|publication[-_]?date|published[-_]?(?:time|date|at)|dc\.date(?:\.issued)?|dcterms\.(?:created|date|issued)|parsely-pub-date|sailthru\.date|citation_(?:publication_|online_)?date)[""'\s/>]", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex DateName();
    [GeneratedRegex(@"\bcontent\s*=\s*[""'](?<v>[^""']{8,40})[""']", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Content();
    [GeneratedRegex(@"\\?""datePublished\\?""\s*:\s*\\?""(?<v>[^""\\]{8,40})\\?""", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Structured();
    [GeneratedRegex(@"<h1\b[^>]*>.*?</h1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex Heading();
    [GeneratedRegex(@"<time\b[^>]*?\bdatetime\s*=\s*[""'](?<v>[^""']{8,40})[""']", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Times();
    [GeneratedRegex(@"\b(?:(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec)[a-z]{0,6}\.?\s+\d{1,2},?\s+20\d\d|\d{1,2}\s+(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec)[a-z]{0,6},?\s+20\d\d)\b", RegexOptions.None, 1000)]
    private static partial Regex Written();
    [GeneratedRegex(@"/(?<y>20\d\d)[/-](?<m>\d{1,2})[/-](?<d>\d{1,2})(?=[/-]|$)", RegexOptions.None, 1000)]
    private static partial Regex InAddress();
    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex Junk();
    [GeneratedRegex(@"<[^>]+>", RegexOptions.None, 1000)]
    private static partial Regex Tags();
    [GeneratedRegex(@"\s+", RegexOptions.None, 1000)]
    private static partial Regex Spaces();
}
