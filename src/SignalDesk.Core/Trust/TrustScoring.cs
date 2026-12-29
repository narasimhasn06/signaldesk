using SignalDesk.Core.Topics;

namespace SignalDesk.Core.Trust;

/// <summary>
/// How well a topic is backed up, 0-100, from things code can check. It is not the chance that the news is true.
/// Original source read 35, independent confirmation 25, facts found word for word 25, the outlets' record 10,
/// no contradictions 5. The interest score (<see cref="TopicScoring"/>) is separate: a topic must pass both.
/// </summary>
public static class TrustScoring
{
    public const string OriginalFactor = "Original source";
    public const string ConfirmedFactor = "Confirmed elsewhere";
    public const string FactsFactor = "Facts match the source";
    public const string RecordFactor = "Outlet record";
    /// <summary>For an original that couldn't be opened while an established outlet's report could.</summary>
    public const int ReportOnlyPoints = 15;
    public const int DefaultMinTrust = 80;
    public const int DefaultMinInterest = 50;
    /// <summary>Topics up to this far below the limit are kept under "Needs a look"; lower ones are hidden.</summary>
    public const int LookBand = 20;
    /// <summary>With fewer facts than this the "word for word" points are reduced.</summary>
    public const int FullFacts = 3;
    /// <summary>Sources that contradict each other always need a person.</summary>
    public const int ConflictCap = 70;

    public static TopicScore Score(FactSheet s)
    {
        var read = s.Pages.Where(p => p.Read && p.Confirms && (p.Role is PageRole.Original or PageRole.Report) && !SiteRecord.IsDiscussion(p.Site)).ToList();
        var parts = new List<ScorePart>();

        // 1. The original source.
        var (original, points, reason) = read.Where(p => p.Role == PageRole.Original).Select(p => Original(p, s.MadeAt)).OrderByDescending(x => x.Points).FirstOrDefault();
        var outlet = read.Where(p => SiteRecord.IsKnownOutlet(p.Site)).OrderBy(p => p.CopyOf is null ? 0 : 1).FirstOrDefault();
        parts.Add(original is not null ? new(OriginalFactor, points, 35, reason)
            : outlet is not null ? new(OriginalFactor, ReportOnlyPoints, 35, $"not opened; read the report on {outlet.Site}")
            : new(OriginalFactor, 0, 35, s.Pages.Count > 0 && s.Pages.All(p => !p.Read) ? "no source page could be opened" : "no page Echo read states the main news"));

        // 2. Someone else, on another site, reporting the same facts.
        var basis = original ?? outlet;
        var reports = basis is null ? [] : read.Where(p => p.Role == PageRole.Report
            && SiteRecord.Publisher(p.Site) != SiteRecord.Publisher(basis.Site)).ToList();
        // A reprint is the same source twice.
        var others = reports.Where(p => p.CopyOf is null).ToList();
        var strong = others.FirstOrDefault(p => SiteRecord.HasRecord(p.Site));
        parts.Add(strong is not null ? new(ConfirmedFactor, 25, 25, $"{strong.Site} reports it too")
            : others.Count > 0 ? new(ConfirmedFactor, 10, 25, $"only {others[0].Site}, a site Echo doesn't know")
            : reports.Count > 0 ? new(ConfirmedFactor, 0, 25, $"{reports[0].Site} repeats {reports[0].CopyOf} almost word for word")
            : new(ConfirmedFactor, 0, 25, "no independent report found"));

        // 3. Facts whose quote is in the page, word for word.
        var facts = s.Facts.Count;
        var proven = s.Facts.Count(f => f.Verified);
        var share = facts == 0 ? 0 : (double)proven / facts * Math.Min(1.0, (double)facts / FullFacts);
        parts.Add(new(FactsFactor, Math.Round(25 * share, 1), 25,
            facts == 0 ? "no facts could be taken from the source" : $"{proven} of {facts} facts found word for word"));

        // 4. The outlets' record.
        parts.Add(read.Any(p => SiteRecord.HasRecord(p.Site))
            ? new(RecordFactor, 10, 10, "an official site or an established outlet") : new(RecordFactor, 0, 10, "no site Echo knows"));

        // 5. Contradictions.
        parts.Add(read.Count == 0 ? new("No contradictions", 0, 5, "nothing to compare")
            : s.Conflicts.Count == 0 ? new("No contradictions", 5, 5, "the pages agree")
            : new("No contradictions", 0, 5, Cut(s.Conflicts[0], 160)));

        var total = (int)Math.Floor(parts.Sum(p => p.Points) + 1e-9);
        if (s.Conflicts.Count > 0) total = Math.Min(total, ConflictCap);
        return new TopicScore(Math.Clamp(total, 0, 100), parts);
    }

    /// <summary>What a page the story comes from is worth: a site that speaks for the maker, a GitHub project by its owner and use, or an unknown site.</summary>
    private static (SheetPage Page, int Points, string Reason) Original(SheetPage p, DateTime now)
    {
        if (SiteRecord.Publisher(p.Site) == "github.com")
        {
            if (p.Repository is null) return (p, RepositoryTrust.Some, "read it on GitHub, but GitHub gave no details about the project");
            var (points, reason) = RepositoryTrust.Check(p.Repository, now);
            return (p, points, reason);
        }
        return SiteRecord.IsOfficial(p.Site) || SiteRecord.IsJournal(p.Site) ? (p, 35, $"read {p.Site}")
            : (p, 25, $"read {p.Site}, which Echo doesn't know as an official site");
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
