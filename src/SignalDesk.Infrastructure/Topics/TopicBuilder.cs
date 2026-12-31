using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Radar;
using SignalDesk.Core.Topics;
using SignalDesk.Core.Trust;
using SignalDesk.Infrastructure.Ai;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Research;

namespace SignalDesk.Infrastructure.Topics;

public sealed record TopicBuildResult(Guid ShiftId, int NewsItems, int Topics, IReadOnlyList<Topic> Cards, IReadOnlyList<string> Notes, int NeedsLook = 0, int Checked = 0);

/// <summary>
/// After a shift: embed the news of the last 48 hours, group it into topics, score every topic, let Gemini rate the
/// technical depth of the best ones, write cards for the top few, and store it all. Without Gemini every step still works
/// in a simpler way (titles instead of embeddings, depth counted as 3/5, the best headline as the card), and Notes says so.
/// Before a topic becomes a card, Echo reads its sources in full and scores how well it is backed up (TrustScoring):
/// only topics that pass both the interest and the trust limit are cards; those just below are kept as "Needs a look".
/// </summary>
public sealed partial class TopicBuilder(SignalDeskDbContext db, GeminiClient gemini, IOptions<TopicsOptions> options,
    TopicResearcher researcher, PageReader pages, TimeProvider clock, ILogger<TopicBuilder> log, Echo.WorkLog work)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class Candidate
    {
        public required List<NewsItem> Items { get; init; }
        public required string TitleKey { get; init; }
        public float[]? Vector { get; init; }
        public required List<string> Links { get; set; }
        public List<string> SourceNames => Items.SelectMany(i => i.SourceNames).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        public NewsItem Lead => Items.OrderByDescending(i => i.MaxSourceWeight).ThenByDescending(i => i.SourceCount).ThenBy(i => i.PublishedAt).First();
        public double Penalty { get; set; }
        public string? PenaltyReason { get; set; }
        public int? Depth { get; set; }
        public string? DepthReason { get; set; }
        public TopicScore Score { get; set; } = new(0, []);
        public ResearchResult? Research { get; set; }
        public bool DateUnknown => Items.All(i => i.DateUnknown);
        /// <summary>The newest report whose date is known; without any, when it was found.</summary>
        public DateTime NewestAt => DateUnknown ? Items.Max(i => i.PublishedAt) : Items.Where(i => !i.DateUnknown).Max(i => i.PublishedAt);
        public string Text => string.Join(" ", Items.Select(i => $"{i.Title}. {i.Summary}"));
    }

    public Task<TopicBuildResult> BuildAsync(Workspace workspace, Guid shiftId, CancellationToken ct = default) =>
        work.RunAsync(workspace.Id, WorkTasks.Topics, "Topics of the day", null, () => BuildTopicsAsync(workspace, shiftId, ct));

    private async Task<TopicBuildResult> BuildTopicsAsync(Workspace workspace, Guid shiftId, CancellationToken ct)
    {
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var notes = new List<string>();

        var settings = await SettingsFor(db, workspace.Id, now, ct);
        var profile = await db.BrandProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.WorkspaceId == workspace.Id, ct);
        var since = now.AddHours(-o.WindowHours);
        var items = await db.NewsItems
            .Where(n => n.WorkspaceId == workspace.Id && n.PublishedAt >= since)
            .OrderByDescending(n => n.PublishedAt).Take(o.MaxItems)
            .ToListAsync(ct);

        // 0. Search results come without a reliable date: take it from the page, and drop what turns out to be older news.
        await DateAsync(items, now, ct);
        var before = items.Count;
        items.RemoveAll(i => i.PublishedAt < since);
        if (items.Count < before) notes.Add($"{before - items.Count} search results left out: published more than {o.WindowHours} hours ago");

        // 1. Embeddings for items that don't have one yet.
        await EmbedAsync(items, notes, ct);

        // 2. Group.
        var groups = TopicClustering.Cluster(
            items.Select(i => new ClusterItem(i.TitleKey, i.Embedding, i.MaxSourceWeight, i.PublishedAt, TopicClustering.RepositoryOf(i.CanonicalUrl))).ToList(),
            o.ClusterThreshold, o.TitleClusterThreshold);
        var candidates = groups.Select(g =>
        {
            var members = g.Select(i => items[i]).ToList();
            return new Candidate
            {
                Items = members,
                TitleKey = members[0].TitleKey,
                Vector = VectorMath.Mean(members.Select(m => m.Embedding)),
                Links = LinksFor(members),
            };
        }).ToList();

        // 3. Novelty against topics picked (14 days) or shown (3 days) before this shift.
        var pastSince = now.AddDays(-14);
        var past = await db.Topics.AsNoTracking()
            .Where(t => t.WorkspaceId == workspace.Id && t.ShiftId != shiftId && t.BuiltAt >= pastSince &&
                        (t.Status == TopicStatus.Picked || (t.SentAt != null && (t.Status == TopicStatus.Card || t.Status == TopicStatus.Skipped))))
            .Select(t => new { t.Title, t.Status, t.Embedding, When = t.DecidedAt ?? t.SentAt ?? t.BuiltAt })
            .ToListAsync(ct);
        var pastTopics = past.Select(p => new PastTopic(p.Title, TitleSimilarity.Normalize(p.Title), p.Embedding, p.Status, p.When)).ToList();
        foreach (var c in candidates)
            (c.Penalty, c.PenaltyReason) = Novelty.Check(c.TitleKey, c.Vector, pastTopics, now, o.NoveltyThreshold, 0.5);

        // 4. Score; Gemini rates the depth of the best few; score again; rank.
        var keywords = TopicScoring.Keywords(settings, profile?.Audience);
        void ScoreAll() { foreach (var c in candidates) c.Score = TopicScoring.Score(Facts(c), settings, keywords, now); }
        ScoreAll();
        await JudgeAsync(candidates.OrderByDescending(c => c.Score.Score).Take(o.JudgeCandidates).ToList(), profile, notes, ct);
        ScoreAll();
        var ranked = candidates.OrderByDescending(c => c.Score.Score).ThenByDescending(c => c.NewestAt).ToList();

        // 5. Cards.
        var cardCount = Math.Clamp(settings.CardsPerBuild, 1, 10);
        List<Candidate> cards;
        List<Candidate> look = [];
        var researched = 0;
        if (researcher.IsConfigured)
        {
            // Read the sources of the most interesting topics; only well-backed ones become cards, so a day may have few or none.
            // New repositories rarely have an independent report, so only the best few of them take a place in that reading list.
            var repos = 0;
            var finalists = ranked.Where(c => c.Score.Score >= settings.MinInterest && (!OnlyRepository(c) || ++repos <= o.ResearchRepositories))
                .Take(Math.Max(cardCount, o.ResearchCandidates)).ToList();
            await ResearchAsync(finalists, settings, notes, ct);
            researched = finalists.Count(c => c.Research is not null);
            var late = finalists.Where(c => IsOldNews(c, since, now)).ToList();
            if (late.Count > 0) notes.Add($"{late.Count} older stories left out: {string.Join("; ", late.Select(c => Short(c.Lead.Title)))}");
            finalists = finalists.Except(late).ToList();
            // An announcement and the reports about it can look like different stories until their pages are read.
            var same = MergeSameStories(finalists);
            if (same.Count > 0)
            {
                notes.Add($"{same.Count} cards about the same story joined");
                candidates.RemoveAll(same.Contains);
                ranked = ranked.Except(same).ToList();
                ScoreAll();
                finalists = finalists.Except(same).OrderByDescending(c => c.Score.Score).ToList();
                ranked = ranked.OrderByDescending(c => c.Score.Score).ThenByDescending(c => c.NewestAt).ToList();
            }
            int Trust(Candidate c) => c.Research?.Trust.Score ?? 0;
            var passed = finalists.Where(c => Trust(c) >= settings.MinTrust).ToList();
            cards = passed.Take(cardCount).ToList();
            look = [.. passed.Skip(cardCount), .. finalists.Where(c => c.Research is not null && Trust(c) < settings.MinTrust
                && Trust(c) >= settings.MinTrust - TrustScoring.LookBand)];
            if (cards.Count == 0) notes.Add($"no topic reached interest {settings.MinInterest} and trust {settings.MinTrust}");
        }
        else
        {
            // Without Gemini nothing can be checked: the best topics with at least two links first, as before.
            notes.Add("trust not checked (no GEMINI_API_KEY)");
            cards = ranked.Where(c => c.Links.Count >= 2).Take(cardCount).ToList();
            if (cards.Count < cardCount) cards.AddRange(ranked.Where(c => c.Links.Count < 2).Take(cardCount - cards.Count));
            cards = [.. cards.OrderBy(c => ranked.IndexOf(c))];
            if (cards.Any(c => c.Links.Count < 2)) notes.Add("some cards have only one source link (a quiet news day)");
        }
        List<Candidate> shown = [.. cards, .. look];
        var texts = await WriteCardsAsync(shown, profile, notes, ct);

        // 6. Replace this shift's undecided topics, then store.
        var old = await db.Topics.Where(t => t.ShiftId == shiftId && t.DecidedAt == null).ToListAsync(ct);
        db.Topics.RemoveRange(old);

        var keep = ranked.Take(cardCount + Math.Max(0, o.KeepCandidates)).Union(shown).ToList();
        var stored = new List<Topic>();
        foreach (var c in keep)
        {
            var card = shown.IndexOf(c) is >= 0 and var at ? texts[at] : null;
            var topic = new Topic
            {
                WorkspaceId = workspace.Id,
                ShiftId = shiftId,
                BuiltAt = now,
                Rank = ranked.IndexOf(c) + 1,
                Status = cards.Contains(c) ? TopicStatus.Card : look.Contains(c) ? TopicStatus.NeedsLook : TopicStatus.Candidate,
                Title = Trim(card?.Title ?? c.Lead.Title, 200),
                WhatHappened = Trim(card?.WhatHappened ?? c.Lead.Summary, 600),
                WhyItMatters = Trim(card?.WhyItMatters ?? "", 400),
                Angle = Trim(card?.Angle ?? "", 300),
                Score = c.Score.Score,
                Breakdown = JsonSerializer.Serialize(c.Score.Parts, Json),
                Links = [.. c.Links.Take(3)],
                SourceNames = c.SourceNames,
                ItemCount = c.Items.Count,
                NewestAt = c.NewestAt,
                Embedding = c.Vector,
                Sources = c.Items.Select(i => new TopicSource { NewsItemId = i.Id }).ToList(),
            };
            if (c.Research is { } r) Attach(topic, r, now);
            stored.Add(topic);
        }
        db.Topics.AddRange(stored);
        await db.SaveChangesAsync(CancellationToken.None);

        log.LogInformation("Topics for {Workspace}: {Items} items → {Topics} topics, {Checked} read in full, {Cards} cards, {Look} need a look. {Notes}",
            workspace.Slug, items.Count, candidates.Count, researched, cards.Count, look.Count, string.Join("; ", notes));
        return new TopicBuildResult(shiftId, items.Count, candidates.Count,
            stored.Where(t => t.Status == TopicStatus.Card).OrderBy(t => t.Rank).ToList(), notes, look.Count, researched);
    }

    /// <summary>
    /// The pages behind the story show it isn't new. When only the search found it, one such page older than the window is enough. Any other
    /// story may lean on an earlier page, but not when every dated page is over a week old: a day-old list of links about a language
    /// announced seven weeks ago is not news about that language (28 Dec 2026).
    /// </summary>
    private static bool IsOldNews(Candidate c, DateTime since, DateTime now)
    {
        var dates = c.Research?.Sheet.Pages.Where(p => p.Confirms && p.Published is not null).Select(p => p.Published!.Value).ToList() ?? [];
        if (dates.Count == 0) return false;
        return c.Items.All(i => i.Origin == SourceKind.GroundedSearch) ? dates.Min() < since : dates.Max() < now.AddDays(-7);
    }

    /// <summary>
    /// Joins finalists that rest on the same original page or prove two facts with the same sentences (one could be a stock phrase). The better-backed one stays and
    /// takes over the other's reports. Returns the ones that were joined into another.
    /// </summary>
    private static List<Candidate> MergeSameStories(List<Candidate> finalists)
    {
        static HashSet<string> Originals(Candidate c) =>
            [.. c.Research!.Sheet.Pages.Where(p => p.Role == PageRole.Original && p.Confirms).Select(p => UrlCanonicalizer.Canonicalize(p.Url) ?? p.Url)];
        static HashSet<string> Sentences(Candidate c) =>
            [.. c.Research!.Sheet.Verified.Select(f => Quotes.Normalize(f.Quote)).Where(q => q.Split(' ').Length >= 10)];
        var kept = new List<(Candidate Topic, HashSet<string> Originals, HashSet<string> Sentences)>();
        var joined = new List<Candidate>();
        foreach (var c in finalists.Where(c => c.Research is not null).OrderByDescending(c => c.Research!.Trust.Score).ThenByDescending(c => c.Score.Score))
        {
            var (originals, sentences) = (Originals(c), Sentences(c));
            var (into, knownPages, knownSentences) = kept.FirstOrDefault(k => k.Originals.Overlaps(originals) || k.Sentences.Count(sentences.Contains) >= 2);
            if (into is null) { kept.Add((c, originals, sentences)); continue; }
            into.Items.AddRange(c.Items);
            into.Links = LinksFor(into.Items);
            into.Depth = into.Depth is null ? c.Depth : c.Depth is null ? into.Depth : Math.Max(into.Depth.Value, c.Depth.Value);
            if (c.Penalty > into.Penalty) (into.Penalty, into.PenaltyReason) = (c.Penalty, c.PenaltyReason);
            knownPages.UnionWith(originals);
            knownSentences.UnionWith(sentences);
            joined.Add(c);
        }
        return joined;
    }

    private static bool OnlyRepository(Candidate c) => c.Items.SelectMany(i => i.AlsoUrls.Prepend(i.Url))
        .All(u => Uri.TryCreate(u, UriKind.Absolute, out var x) && (SiteRecord.Publisher(x.Host) == "github.com" || SiteRecord.IsDiscussion(x.Host)));

    /// <summary>Puts the fact sheet, the trust score and the page texts on a topic (replacing earlier ones).</summary>
    public static void Attach(Topic topic, ResearchResult r, DateTime now)
    {
        topic.Trust = r.Trust.Score;
        topic.TrustBreakdown = JsonSerializer.Serialize(r.Trust.Parts, Json);
        topic.FactSheet = JsonSerializer.Serialize(r.Sheet, TopicResearcher.Json);
        topic.Pages = r.Texts.Select(t => new TopicPage { TopicId = topic.Id, Number = t.Number, Url = t.Url, Text = Clean(t.Text), ReadAt = now }).ToList();
        // The card links to what Echo read, not to a forum thread about it.
        var read = r.Sheet.Pages.Where(p => p.Read && p.Confirms).Select(p => p.Url).ToList();
        if (read.Count > 0) topic.Links = [.. read.Concat(topic.Links).Distinct(StringComparer.OrdinalIgnoreCase).Take(3)];
    }

    /// <summary>Postgres text can't hold a zero character.</summary>
    private static string Clean(string s) => s.Replace("\0", "", StringComparison.Ordinal);

    /// <summary>
    /// Reads the finalists' sources, a few topics at a time. Topics that lack only an independent report then get a search of their own
    /// for other reports, and are read again with those. A time limit keeps the morning call short; a topic not finished by then simply isn't a card.
    /// </summary>
    private async Task ResearchAsync(List<Candidate> finalists, TopicSettings settings, List<string> notes, CancellationToken ct)
    {
        if (finalists.Count == 0) return;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(options.Value.ResearchSeconds));
        // A site the owner blocked is no evidence either.
        bool Usable(string url) => SiteRules.Allows(url, settings.AllowedSites, settings.BlockedSites);
        List<string> Urls(Candidate c) => c.Items.OrderByDescending(i => i.MaxSourceWeight).SelectMany(i => new[] { i.Url }.Concat(i.AlsoUrls)).Where(Usable).ToList();
        try
        {
            var pace = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = limit.Token };
            await Parallel.ForEachAsync(finalists, pace, async (c, token) => c.Research = await researcher.ResearchAsync(c.Lead.Title, Urls(c), token));

            var alone = finalists.Where(c => c.Research is { } r && TopicResearcher.WorthSearching(r, settings.MinTrust))
                .Take(options.Value.SearchCandidates).ToList();
            var reports = await researcher.FindReportsAsync(alone.Select(c => c.Lead.Title).ToList(), limit.Token);
            await Parallel.ForEachAsync(alone.Select((c, i) => (c, i)).Where(x => reports.TryGetValue(x.i, out var urls) && urls.Count > 0), pace, async (x, token) =>
            {
                var again = await researcher.ResearchAsync(x.c.Lead.Title, [.. Urls(x.c), .. reports[x.i].Where(Usable)], token);
                if (again.Trust.Score > x.c.Research!.Trust.Score || again.Sheet.Conflicts.Count > 0) x.c.Research = again;
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            notes.Add($"reading the sources stopped after {options.Value.ResearchSeconds} s: {finalists.Count(c => c.Research is null)} topics not checked");
        }
    }

    public static async Task<TopicSettings> SettingsFor(SignalDeskDbContext db, Guid workspaceId, DateTime now, CancellationToken ct)
    {
        var s = await db.TopicSettings.SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId, ct);
        if (s is not null) return s;
        s = new TopicSettings { WorkspaceId = workspaceId, UpdatedAt = now };
        db.TopicSettings.Add(s);
        return s;
    }

    private static TopicFacts Facts(Candidate c) => new(
        c.NewestAt, c.SourceNames, c.Items.Max(i => i.MaxSourceWeight), c.Text,
        c.Depth, c.DepthReason, c.Penalty, c.PenaltyReason, c.DateUnknown);

    /// <summary>
    /// Opens the pages of search results that have no date yet or came in with this shift (their date is only the search's word for it).
    /// The pages stay in memory, so reading them again for the fact sheet costs nothing. After 45 seconds the rest stay without a date.
    /// </summary>
    private async Task DateAsync(List<NewsItem> items, DateTime now, CancellationToken ct)
    {
        var open = items.Where(i => i.Origin == SourceKind.GroundedSearch && (i.DateUnknown || i.FirstSeenAt >= now.AddHours(-2))).ToList();
        if (open.Count == 0) return;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        var dates = new System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime>();
        try
        {
            await Parallel.ForEachAsync(open, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = limit.Token }, async (i, token) =>
            {
                if ((await pages.ReadAsync(i.Url, token)).Published is { } date) dates[i.Id] = date;
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { log.LogInformation("Dating search results stopped after 45 s"); }
        foreach (var i in open)
            if (dates.TryGetValue(i.Id, out var date)) i.PublishedAt = date;
    }

    private async Task EmbedAsync(List<NewsItem> items, List<string> notes, CancellationToken ct)
    {
        var missing = items.Where(i => i.Embedding is null).ToList();
        if (missing.Count == 0) return;
        if (!gemini.IsConfigured) { notes.Add("no GEMINI_API_KEY: stories grouped by headline words"); return; }
        try
        {
            var vectors = await gemini.EmbedAsync(missing.Select(i => Trim($"{i.Title}. {i.Summary}", 1500)).ToList(), ct);
            for (var k = 0; k < missing.Count; k++) missing[k].Embedding = VectorMath.Truncate(vectors[k], options.Value.EmbeddingDimensions);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Embeddings failed");
            notes.Add($"embeddings failed ({Short(ex.Message)}): stories without one are grouped by headline words");
        }
    }

    /// <summary>One Gemini call rates the technical depth (1–5) of the best candidates for this audience.</summary>
    private async Task JudgeAsync(List<Candidate> best, BrandProfile? profile, List<string> notes, CancellationToken ct)
    {
        if (best.Count == 0) return;
        if (!gemini.IsConfigured) { notes.Add("depth not rated (no GEMINI_API_KEY)"); return; }
        var audience = string.IsNullOrWhiteSpace(profile?.Audience) ? "developers and founders" : profile!.Audience;
        List<int> open = [.. Enumerable.Range(0, best.Count)];
        string Prompt() =>
            $"You rate AI news topics for this audience: {audience}.\n" +
            "For each topic give \"depth\" from 1 to 5: how much concrete, technical substance it offers this audience " +
            "(1 = gossip, funding or opinion with nothing to try; 2 = research that only researchers can use, or a debate about it; 3 = a product or policy change worth knowing; " +
            "5 = a new model, tool, API, benchmark or technique they can use or test now). Add \"why\" in at most 12 words.\n" +
            "Reply with a JSON array of objects {\"i\": number, \"story\": the topic's headline copied from the list, \"depth\": number, \"why\": string}, one per topic.\n\n" +
            string.Join("\n", open.Select(i => $"{i}. {best[i].Lead.Title} — {Trim(best[i].Lead.Summary, 240)}"));
        try
        {
            // Gemini sometimes rates only some of the list: ask once more for the others.
            for (var attempt = 1; attempt <= 2 && open.Count > 0; attempt++)
            {
                using var doc = GeminiClient.ParseJson(await gemini.GenerateJsonAsync(Prompt(), ct));
                if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object || StoryOf(e, best, open) is not { } i || TopicResearcher.Int(e, "depth") is not { } d) continue;
                    best[i].Depth = Math.Clamp(d, 1, 5);
                    if (e.TryGetProperty("why", out var wv) && wv.ValueKind == JsonValueKind.String) best[i].DepthReason = Trim(wv.GetString() ?? "", 120);
                    open.Remove(i);
                }
            }
            if (open.Count == best.Count) notes.Add("depth judge answered without a list");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Depth judge failed");
            notes.Add($"depth judge failed ({Short(ex.Message)})");
        }
    }

    /// <summary>
    /// Which topic an answer is about, by the headline it repeats and never by its number alone: when Gemini leaves a topic out it
    /// may renumber the rest, and every later text would land on the wrong story (this happened on 25 Dec 2026). Null when unsure.
    /// </summary>
    private static int? StoryOf(JsonElement e, List<Candidate> topics, IEnumerable<int> open)
    {
        if (!e.TryGetProperty("story", out var v) || v.ValueKind != JsonValueKind.String) return null;
        var number = TopicResearcher.Int(e, "i");
        return TitleSimilarity.BestMatch(v.GetString(), open.Select(i => (i, topics[i].Lead.Title)).OrderByDescending(x => x.i == number));
    }

    private sealed record CardText(string Title, string WhatHappened, string WhyItMatters, string Angle);

    /// <summary>
    /// One Gemini call writes the card text for every card. Gemini sometimes answers for only some of them, so the missing
    /// ones are asked for once more; a card still without text shows the lead story's headline, and the notes say so.
    /// </summary>
    private async Task<List<CardText>> WriteCardsAsync(List<Candidate> cards, BrandProfile? profile, List<string> notes, CancellationToken ct)
    {
        var fallback = cards.Select(c => new CardText(c.Lead.Title, c.Lead.Summary, "", "")).ToList();
        if (cards.Count == 0 || !gemini.IsConfigured) return fallback;

        var written = new CardText?[cards.Count];
        for (var attempt = 1; attempt <= 2 && written.Any(w => w is null); attempt++)
        {
            var missing = Enumerable.Range(0, cards.Count).Where(i => written[i] is null).ToList();
            try
            {
                using var doc = GeminiClient.ParseJson((await gemini.AskAsync(CardPrompt(cards, missing, profile), GeminiRole.Writer, ct)).Text);
                if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object || StoryOf(e, cards, missing) is not { } i) continue;
                    if (Read(e) is { } text) written[i] = text;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Card writer failed (try {Attempt})", attempt);
            }
        }
        await ReviewCardsAsync(cards, written, ct);
        var plain = written.Count(w => w is null);
        if (plain > 0) notes.Add($"no card text for {plain} of {cards.Count} topics: they show the lead headline");
        return written.Select((w, i) => w ?? fallback[i]).ToList();
    }

    /// <summary>
    /// A second look at the finished cards against their proven facts, because a headline can twist a true number: "40% of the tasks
    /// were flagged" is not "agents spend 40% of tasks on it". Only cards with facts are checked; a failed check leaves them as they are.
    /// </summary>
    private async Task ReviewCardsAsync(List<Candidate> cards, CardText?[] written, CancellationToken ct)
    {
        var which = Enumerable.Range(0, cards.Count).Where(i => written[i] is not null && cards[i].Research?.Sheet.Verified.Any() == true).ToList();
        if (which.Count == 0) return;
        var prompt = "You check topic cards against their proven facts. For each card compare title, whatHappened, whyItMatters and angle with the FACTS and CONDITIONS.\n" +
            "First compare the card with the MAIN POINT: when the card tells the plan or the task as if it were the outcome, leaves out that something failed, stopped or went " +
            "differently, or makes a problem sound like a success, rewrite all four texts around the main point.\n" +
            "Then look for: a plan told as done (\"will update\" is not \"updated\"); a report told as certain (\"reportedly\", \"may\" must stay); a part told as the whole (code copied from a model is not the model); a word that can be read as something else (\"crypto\" for cryptography); a number that now counts something else than in the fact; a finding about some cases told as if it were all; a feature or access the facts deny " +
            "or give to only one part of the product; a result told without who reports it; anything the facts don't say.\n" +
            "Reply with a JSON array holding only the cards that need a correction, each {\"i\": number, \"story\": its headline copied exactly from the Card line, " +
            "\"title\" (at most 70 characters), \"whatHappened\" (2 short sentences), \"whyItMatters\" (1 sentence), \"angle\" (1 sentence)} with the corrected text in all four. " +
            "Change only what is wrong. Reply [] when every card is right.\n\n" +
            string.Join("\n\n", which.Select(i =>
            {
                var (c, w, sheet) = (cards[i], written[i]!, cards[i].Research!.Sheet);
                return $"Card {i}: {c.Lead.Title}\ntitle: {w.Title}\nwhatHappened: {w.WhatHappened}\nwhyItMatters: {w.WhyItMatters}\nangle: {w.Angle}\n{(sheet.MainPoint is { } main ? $"MAIN POINT: {main}\n" : "")}FACTS:\n" +
                    string.Join("\n", sheet.Verified.Select(f => $"- {f.Text} [source: \"{f.Quote}\"]")) + (sheet.Limits.Count > 0 ? "\nCONDITIONS: " + string.Join("; ", sheet.Limits) : "");
            }));
        try
        {
            using var doc = GeminiClient.ParseJson((await gemini.AskAsync(prompt, GeminiRole.Writer, ct)).Text);
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return;
            foreach (var e in doc.RootElement.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Object && StoryOf(e, cards, which) is { } i && Read(e) is { } text) written[i] = text;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Card check failed");
        }
    }

    /// <summary>The four card texts, or null when one is missing.</summary>
    private static CardText? Read(JsonElement e)
    {
        string S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
        var text = new CardText(S("title"), S("whatHappened"), S("whyItMatters"), S("angle"));
        return text.Title.Length > 0 && text.WhatHappened.Length > 0 && text.WhyItMatters.Length > 0 && text.Angle.Length > 0 ? text : null;
    }

    private static string CardPrompt(List<Candidate> cards, List<int> which, BrandProfile? profile)
    {
        var audience = string.IsNullOrWhiteSpace(profile?.Audience) ? "developers and founders" : profile!.Audience;
        var voice = profile?.Voice ?? "";
        var banned = profile?.BannedWords.Count > 0 ? $" Never use these words: {string.Join(", ", profile.BannedWords)}." : "";
        // A topic whose sources were read is described from its proven facts; otherwise from the reports' summaries.
        string Block(Candidate c)
        {
            var facts = c.Research?.Sheet.Verified.ToList() ?? [];
            return facts.Count > 0
                ? (c.Research!.Sheet.MainPoint is { } main ? $"MAIN POINT: {main}\n" : "") + string.Join("\n", facts.Select(f => $"- {f.Text}{(f.SelfReported ? $" (reported by {(f.SaidBy.Length > 0 ? f.SaidBy : "the maker")}, not independently measured)" : "")}"))
                : string.Join("\n", c.Items.OrderByDescending(x => x.MaxSourceWeight).Take(4).Select(x => $"- {x.Title} ({string.Join(", ", x.SourceNames)}): {Trim(x.Summary, 300)}"));
        }
        return $"You prepare topic cards for a content creator. Audience: {audience}. Voice: {voice}.{banned}\n" +
            "For each topic write: \"title\" (at most 70 characters, plain and specific), \"whatHappened\" (exactly 2 short sentences, " +
            "facts only from the reports given; say who reports a figure that nobody independent measured), \"whyItMatters\" (1 sentence for this audience), " +
            "\"angle\" (1 sentence: the post or Short this creator could make). No hype, no emoji. " +
            "Where a topic has a MAIN POINT, the title and whatHappened tell exactly that, even when the Topic line says something else, and the angle builds on it. A number keeps the meaning it has in the report, and a result that a report calls preliminary is called preliminary. A technical word that is also a product name (perplexity) is explained in a few plain words. Do not add facts that are not in the reports.\n" +
            $"Reply with a JSON array of exactly {which.Count} objects, one for every topic, {{\"i\": the topic's number, \"story\": its headline copied exactly from the Topic line, \"title\", \"whatHappened\", \"whyItMatters\", \"angle\"}}. " +
            "All six keys are required.\n\n" + string.Join("\n\n", which.Select(i => $"Topic {i}: {cards[i].Lead.Title}\n{Block(cards[i])}"));
    }

    /// <summary>
    /// The card's links: each item's link, highest source weight first, one per site; a Hacker News discussion
    /// counts as an extra link when the story was there. Up to three.
    /// </summary>
    public static List<string> LinksFor(IReadOnlyList<NewsItem> members)
    {
        var links = new List<string>();
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var canon = new HashSet<string>(StringComparer.Ordinal);
        void Add(string url, bool oncePerSite)
        {
            var c = UrlCanonicalizer.Canonicalize(url);
            if (c is null || !canon.Add(c)) return;
            var host = UrlCanonicalizer.HostOf(c);
            if (oncePerSite && !hosts.Add(host)) return;
            links.Add(url);
        }
        var best = members.OrderByDescending(m => m.MaxSourceWeight).ThenBy(m => m.PublishedAt).ToList();
        foreach (var m in best) Add(m.Url, oncePerSite: true);
        foreach (var m in best)
            foreach (var u in m.AlsoUrls) Add(u, oncePerSite: true);
        foreach (var m in members)
            foreach (Match hn in HackerNewsLink().Matches(m.Summary)) Add(hn.Value, oncePerSite: false);
        return links.Take(3).ToList();
    }

    [GeneratedRegex(@"https://news\.ycombinator\.com/item\?id=\d+")]
    private static partial Regex HackerNewsLink();

    private static string Trim(string? text, int max)
    {
        var t = (text ?? "").Trim();
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }

    private static string Short(string message) => message.Length <= 120 ? message : message[..120] + "…";
}
