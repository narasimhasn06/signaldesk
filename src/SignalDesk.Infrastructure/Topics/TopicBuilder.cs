using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Radar;
using SignalDesk.Core.Topics;
using SignalDesk.Infrastructure.Ai;
using SignalDesk.Infrastructure.Persistence;

namespace SignalDesk.Infrastructure.Topics;

public sealed record TopicBuildResult(Guid ShiftId, int NewsItems, int Topics, IReadOnlyList<Topic> Cards, IReadOnlyList<string> Notes);

/// <summary>
/// After a shift: embed the news of the last 48 hours, group it into topics, score every topic, let Gemini rate the
/// technical depth of the best ones, write cards for the top few, and store it all. Without Gemini every step still works
/// in a simpler way (titles instead of embeddings, depth counted as 3/5, the best headline as the card), and Notes says so.
/// </summary>
public sealed partial class TopicBuilder(SignalDeskDbContext db, GeminiClient gemini, IOptions<TopicsOptions> options,
    TimeProvider clock, ILogger<TopicBuilder> log)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class Candidate
    {
        public required List<NewsItem> Items { get; init; }
        public required string TitleKey { get; init; }
        public float[]? Vector { get; init; }
        public required List<string> Links { get; init; }
        public List<string> SourceNames => Items.SelectMany(i => i.SourceNames).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        public NewsItem Lead => Items.OrderByDescending(i => i.MaxSourceWeight).ThenByDescending(i => i.SourceCount).ThenBy(i => i.PublishedAt).First();
        public double Penalty { get; set; }
        public string? PenaltyReason { get; set; }
        public int? Depth { get; set; }
        public string? DepthReason { get; set; }
        public TopicScore Score { get; set; } = new(0, []);
        public string Text => string.Join(" ", Items.Select(i => $"{i.Title}. {i.Summary}"));
    }

    public async Task<TopicBuildResult> BuildAsync(Workspace workspace, Guid shiftId, CancellationToken ct = default)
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

        // 1. Embeddings for items that don't have one yet.
        await EmbedAsync(items, notes, ct);

        // 2. Group.
        var groups = TopicClustering.Cluster(
            items.Select(i => new ClusterItem(i.TitleKey, i.Embedding, i.MaxSourceWeight, i.PublishedAt)).ToList(),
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
        var ranked = candidates.OrderByDescending(c => c.Score.Score).ThenByDescending(c => c.Items.Max(i => i.PublishedAt)).ToList();

        // 5. Cards: the best topics with at least two links first, then the best of the rest if there aren't enough.
        var cardCount = Math.Clamp(settings.CardsPerBuild, 1, 10);
        var cards = ranked.Where(c => c.Links.Count >= 2).Take(cardCount).ToList();
        if (cards.Count < cardCount) cards.AddRange(ranked.Where(c => c.Links.Count < 2).Take(cardCount - cards.Count));
        cards = [.. cards.OrderBy(c => ranked.IndexOf(c))];
        if (cards.Any(c => c.Links.Count < 2)) notes.Add("some cards have only one source link (a quiet news day)");
        var texts = await WriteCardsAsync(cards, profile, notes, ct);

        // 6. Replace this shift's undecided topics, then store.
        var old = await db.Topics.Where(t => t.ShiftId == shiftId && t.DecidedAt == null).ToListAsync(ct);
        db.Topics.RemoveRange(old);

        var keep = ranked.Take(cardCount + Math.Max(0, o.KeepCandidates)).Union(cards).ToList();
        var stored = new List<Topic>();
        foreach (var c in keep)
        {
            var isCard = cards.Contains(c);
            var card = isCard ? texts[cards.IndexOf(c)] : null;
            var topic = new Topic
            {
                WorkspaceId = workspace.Id,
                ShiftId = shiftId,
                BuiltAt = now,
                Rank = ranked.IndexOf(c) + 1,
                Status = isCard ? TopicStatus.Card : TopicStatus.Candidate,
                Title = Trim(card?.Title ?? c.Lead.Title, 200),
                WhatHappened = Trim(card?.WhatHappened ?? c.Lead.Summary, 600),
                WhyItMatters = Trim(card?.WhyItMatters ?? "", 400),
                Angle = Trim(card?.Angle ?? "", 300),
                Score = c.Score.Score,
                Breakdown = JsonSerializer.Serialize(c.Score.Parts, Json),
                Links = [.. c.Links.Take(3)],
                SourceNames = c.SourceNames,
                ItemCount = c.Items.Count,
                NewestAt = c.Items.Max(i => i.PublishedAt),
                Embedding = c.Vector,
                Sources = c.Items.Select(i => new TopicSource { NewsItemId = i.Id }).ToList(),
            };
            stored.Add(topic);
        }
        db.Topics.AddRange(stored);
        await db.SaveChangesAsync(CancellationToken.None);

        log.LogInformation("Topics for {Workspace}: {Items} items → {Topics} topics, {Cards} cards. {Notes}",
            workspace.Slug, items.Count, candidates.Count, cards.Count, string.Join("; ", notes));
        return new TopicBuildResult(shiftId, items.Count, candidates.Count,
            stored.Where(t => t.Status == TopicStatus.Card).OrderBy(t => t.Rank).ToList(), notes);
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
        c.Items.Max(i => i.PublishedAt), c.SourceNames, c.Items.Max(i => i.MaxSourceWeight), c.Text,
        c.Depth, c.DepthReason, c.Penalty, c.PenaltyReason);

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
        var list = string.Join("\n", best.Select((c, i) => $"{i}. {c.Lead.Title} — {Trim(c.Lead.Summary, 240)}"));
        var prompt =
            $"You rate AI news topics for this audience: {audience}.\n" +
            "For each topic give \"depth\" from 1 to 5: how much concrete, technical substance it offers this audience " +
            "(1 = gossip, funding or opinion with nothing to try; 3 = a product or policy change worth knowing; " +
            "5 = a new model, tool, API, benchmark or technique they can use or test now). Add \"why\" in at most 12 words.\n" +
            "Reply with a JSON array of objects {\"i\": number, \"depth\": number, \"why\": string}, one per topic.\n\n" + list;
        try
        {
            using var doc = GeminiClient.ParseJson(await gemini.GenerateJsonAsync(prompt, ct));
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) { notes.Add("depth judge answered without a list"); return; }
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (!e.TryGetProperty("i", out var iv) || !iv.TryGetInt32(out var i) || i < 0 || i >= best.Count) continue;
                if (e.TryGetProperty("depth", out var dv) && dv.TryGetInt32(out var d)) best[i].Depth = Math.Clamp(d, 1, 5);
                if (e.TryGetProperty("why", out var wv) && wv.ValueKind == JsonValueKind.String) best[i].DepthReason = Trim(wv.GetString() ?? "", 120);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Depth judge failed");
            notes.Add($"depth judge failed ({Short(ex.Message)})");
        }
    }

    private sealed record CardText(string Title, string WhatHappened, string WhyItMatters, string Angle);

    /// <summary>One Gemini call writes the card text for every card; without Gemini the lead story's headline is used.</summary>
    private async Task<List<CardText>> WriteCardsAsync(List<Candidate> cards, BrandProfile? profile, List<string> notes, CancellationToken ct)
    {
        var fallback = cards.Select(c => new CardText(c.Lead.Title, c.Lead.Summary, "", "")).ToList();
        if (cards.Count == 0 || !gemini.IsConfigured) return fallback;

        var audience = string.IsNullOrWhiteSpace(profile?.Audience) ? "developers and founders" : profile!.Audience;
        var voice = profile?.Voice ?? "";
        var banned = profile?.BannedWords.Count > 0 ? $" Never use these words: {string.Join(", ", profile.BannedWords)}." : "";
        var blocks = string.Join("\n\n", cards.Select((c, i) =>
            $"Topic {i}:\n" + string.Join("\n", c.Items.OrderByDescending(x => x.MaxSourceWeight).Take(4)
                .Select(x => $"- {x.Title} ({string.Join(", ", x.SourceNames)}): {Trim(x.Summary, 300)}"))));
        var prompt =
            $"You prepare topic cards for a content creator. Audience: {audience}. Voice: {voice}.{banned}\n" +
            "For each topic write: \"title\" (at most 70 characters, plain and specific), \"whatHappened\" (exactly 2 short sentences, " +
            "facts only from the reports given), \"whyItMatters\" (1 sentence for this audience), \"angle\" (1 sentence: the post or " +
            "Short this creator could make). No hype, no emoji. Do not add facts that are not in the reports.\n" +
            "Reply with a JSON array of objects {\"i\": number, \"title\", \"whatHappened\", \"whyItMatters\", \"angle\"}.\n\n" + blocks;
        try
        {
            using var doc = GeminiClient.ParseJson(await gemini.GenerateJsonAsync(prompt, ct));
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) { notes.Add("card writer answered without a list"); return fallback; }
            var result = new List<CardText>(fallback);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (!e.TryGetProperty("i", out var iv) || !iv.TryGetInt32(out var i) || i < 0 || i >= cards.Count) continue;
                string S(string k, string d) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : d;
                result[i] = new CardText(S("title", fallback[i].Title), S("whatHappened", fallback[i].WhatHappened),
                    S("whyItMatters", ""), S("angle", ""));
            }
            return result;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Card writer failed");
            notes.Add($"card writer failed ({Short(ex.Message)}): cards show the lead headline");
            return fallback;
        }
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
