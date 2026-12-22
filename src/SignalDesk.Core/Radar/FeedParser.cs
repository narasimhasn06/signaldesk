using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace SignalDesk.Core.Radar;

/// <summary>Reads RSS 2.0, RSS 1.0 (RDF) and Atom feeds into collected items. Tolerant: a bad entry is skipped.</summary>
public static partial class FeedParser
{
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Content = "http://purl.org/rss/1.0/modules/content/";
    private static readonly XNamespace Rss1 = "http://purl.org/rss/1.0/";

    /// <exception cref="FormatException">The text is not a feed.</exception>
    public static IReadOnlyList<CollectedItem> Parse(string xml, int maxItems = 50)
    {
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersFromEntities = 1024 };
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF', ' ', '\r', '\n', '\t')), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new FormatException($"Not a valid feed: {ex.Message}", ex);
        }

        var root = doc.Root ?? throw new FormatException("Empty feed.");
        IEnumerable<CollectedItem?> items = root.Name.LocalName switch
        {
            "rss" => root.Element("channel")?.Elements("item").Select(FromRss) ?? [],
            "feed" when root.Name.Namespace == Atom => root.Elements(Atom + "entry").Select(FromAtom),
            "RDF" => root.Elements(Rss1 + "item").Select(FromRss1),
            _ => throw new FormatException($"Not an RSS or Atom feed (root element <{root.Name.LocalName}>)."),
        };
        return items.OfType<CollectedItem>().Take(maxItems).ToList();
    }

    private static CollectedItem? FromRss(XElement e)
    {
        var title = Text(e.Element("title"));
        var link = Text(e.Element("link"));
        if (string.IsNullOrWhiteSpace(link))
        {
            var guid = e.Element("guid");
            if (guid is not null && (string?)guid.Attribute("isPermaLink") != "false") link = Text(guid);
        }
        var summary = Text(e.Element("description")) ?? Text(e.Element(Content + "encoded"));
        var date = ParseDate(Text(e.Element("pubDate"))) ?? ParseDate(Text(e.Element(Dc + "date")));
        return Make(title, summary, link, date);
    }

    private static CollectedItem? FromAtom(XElement e)
    {
        var title = Text(e.Element(Atom + "title"));
        var links = e.Elements(Atom + "link").ToList();
        var link = links.FirstOrDefault(l => (string?)l.Attribute("rel") is null or "alternate");
        var href = (string?)(link ?? links.FirstOrDefault())?.Attribute("href");
        var summary = Text(e.Element(Atom + "summary")) ?? Text(e.Element(Atom + "content"));
        var date = ParseDate(Text(e.Element(Atom + "published"))) ?? ParseDate(Text(e.Element(Atom + "updated")));
        return Make(title, summary, href, date);
    }

    private static CollectedItem? FromRss1(XElement e) =>
        Make(Text(e.Element(Rss1 + "title")), Text(e.Element(Rss1 + "description")), Text(e.Element(Rss1 + "link")),
            ParseDate(Text(e.Element(Dc + "date"))));

    private static CollectedItem? Make(string? title, string? summary, string? url, DateTime? date)
    {
        var t = CleanText(title);
        if (t.Length == 0 || string.IsNullOrWhiteSpace(url)) return null;
        var s = CleanText(summary);
        if (s.Length > 600) s = s[..599].TrimEnd() + "…";
        return new CollectedItem(t, s.Length == 0 ? null : s, url.Trim(), date);
    }

    private static string? Text(XElement? e) => e is null ? null : e.Value;

    /// <summary>Strips HTML tags and entities and collapses white space.</summary>
    public static string CleanText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var noTags = Tags().Replace(html, " ");
        var decoded = WebUtility.HtmlDecode(noTags);
        return Spaces().Replace(decoded, " ").Trim();
    }

    /// <summary>RFC 822 dates (RSS: "Mon, 21 Dec 2026 09:30:00 +0530" or "GMT"/"EST") and ISO 8601 (Atom). Null when unreadable.</summary>
    public static DateTime? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim();

        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var iso))
            return iso.UtcDateTime;

        // RFC 822 with a named zone: swap the name for an offset .NET can read.
        var m = Rfc822Zone().Match(s);
        if (m.Success)
        {
            var zone = m.Groups["zone"].Value.ToUpperInvariant();
            var offset = zone switch
            {
                "GMT" or "UT" or "UTC" or "Z" => "+0000",
                "EST" => "-0500", "EDT" => "-0400", "CST" => "-0600", "CDT" => "-0500",
                "MST" => "-0700", "MDT" => "-0600", "PST" => "-0800", "PDT" => "-0700",
                "IST" => "+0530",
                _ => zone,
            };
            var rest = m.Groups["rest"].Value.Trim();
            string[] formats = ["d MMM yyyy HH:mm:ss zzz", "d MMM yyyy HH:mm zzz", "dd MMM yyyy HH:mm:ss zzz", "d MMM yy HH:mm:ss zzz"];
            var candidate = $"{rest} {offset.Insert(offset.Length - 2, ":")}";
            if (DateTimeOffset.TryParseExact(candidate, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var rfc))
                return rfc.UtcDateTime;
        }
        return null;
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // "Mon, 21 Dec 2026 09:30:00 GMT" → rest "21 Dec 2026 09:30:00", zone "GMT"; also "+0530".
    [GeneratedRegex(@"^(?:[A-Za-z]{3},\s*)?(?<rest>\d{1,2}\s+[A-Za-z]{3}\s+\d{2,4}\s+\d{1,2}:\d{2}(?::\d{2})?)\s*(?<zone>[A-Za-z]{1,4}|[+-]\d{4})$")]
    private static partial Regex Rfc822Zone();
}
