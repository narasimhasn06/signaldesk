namespace SignalDesk.Core.Domain;

// Day 4: topics. After each shift Echo groups the news of the last 48 hours into topics (one story, many outlets),
// scores them, writes a card for the best few and sends those cards to the owner on Telegram.

public enum TopicStatus
{
    /// <summary>Scored but not among the cards of its build.</summary>
    Candidate = 0,
    /// <summary>One of the top cards, waiting for the owner.</summary>
    Card = 1,
    /// <summary>The owner picked it: Day 5's writer turns it into a content pack.</summary>
    Picked = 2,
    Skipped = 3,
    /// <summary>Merged into another topic (CombinedIntoId).</summary>
    Combined = 4,
    /// <summary>Interesting, but its trust score is just below the limit: shown on the web page, never sent to Telegram.</summary>
    NeedsLook = 5,
}

public sealed class Topic
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    /// <summary>The shift whose news this topic was built from; a rebuild for the same shift replaces undecided topics.</summary>
    public Guid ShiftId { get; set; }
    public DateTime BuiltAt { get; set; }
    /// <summary>1 = best of its build.</summary>
    public int Rank { get; set; }
    public TopicStatus Status { get; set; } = TopicStatus.Candidate;

    public required string Title { get; set; }
    public string WhatHappened { get; set; } = "";
    public string WhyItMatters { get; set; } = "";
    public string Angle { get; set; } = "";

    /// <summary>0–100.</summary>
    public int Score { get; set; }
    /// <summary>JSON array of ScorePart: factor, points, max points and the reason in words.</summary>
    public string Breakdown { get; set; } = "[]";
    /// <summary>0–100, or null when the topic was not researched (<see cref="Trust.TrustScoring"/>).</summary>
    public int? Trust { get; set; }
    /// <summary>JSON array of ScorePart for the trust score.</summary>
    public string TrustBreakdown { get; set; } = "[]";
    /// <summary>JSON FactSheet: the pages read, the facts with their quotes, limits and contradictions.</summary>
    public string? FactSheet { get; set; }
    /// <summary>The 2–3 source links shown on the card.</summary>
    public List<string> Links { get; set; } = [];
    public List<string> SourceNames { get; set; } = [];
    public int ItemCount { get; set; }
    public DateTime NewestAt { get; set; }
    /// <summary>Mean of the items' embeddings (null when Gemini embeddings were not available).</summary>
    public float[]? Embedding { get; set; }

    public long? TelegramMessageId { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? DecidedAt { get; set; }
    /// <summary>A user id, or "telegram:{chat id}".</summary>
    public string? DecidedBy { get; set; }
    /// <summary>"web" or "telegram".</summary>
    public string? DecidedVia { get; set; }
    public Guid? CombinedIntoId { get; set; }
    /// <summary>Telegram: Combine was tapped on this card first; the next Combine tap merges into it.</summary>
    public DateTime? CombinePendingAt { get; set; }

    public List<TopicSource> Sources { get; set; } = [];
    public List<TopicPage> Pages { get; set; } = [];
}

/// <summary>The text Echo read from one source page, kept so the fact-check can compare drafts with the full source.</summary>
public sealed class TopicPage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TopicId { get; set; }
    /// <summary>The page's number on the fact sheet.</summary>
    public int Number { get; set; }
    public string Url { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime ReadAt { get; set; }
}

/// <summary>Which news items a topic is made of.</summary>
public sealed class TopicSource
{
    public Guid TopicId { get; set; }
    public Guid NewsItemId { get; set; }
    public NewsItem? NewsItem { get; set; }
}

/// <summary>How a workspace ranks topics. The five weights add up to 100.</summary>
public sealed class TopicSettings
{
    public Guid WorkspaceId { get; set; }
    public int WeightRecency { get; set; } = 20;
    public int WeightSources { get; set; } = 25;
    public int WeightDepth { get; set; } = 20;
    public int WeightFit { get; set; } = 20;
    public int WeightNovelty { get; set; } = 15;
    /// <summary>How many top topics become cards (1–10).</summary>
    public int CardsPerBuild { get; set; } = 6;
    /// <summary>A topic needs at least this trust score to become a daily card.</summary>
    public int MinTrust { get; set; } = 80;
    /// <summary>...and at least this interest score.</summary>
    public int MinInterest { get; set; } = 50;
    /// <summary>Send the cards to the owner's Telegram after each build.</summary>
    public bool SendToTelegram { get; set; }
    /// <summary>Words this audience cares about; a topic that mentions them fits better.</summary>
    public List<string> FocusKeywords { get; set; } = [];
    /// <summary>Day 12: Echo may move the five weights a little each week, towards what did well.</summary>
    public bool LearnWeights { get; set; } = true;
    /// <summary>Day 12: the owner's own five weights, once Echo has moved them (recency, sources, depth, fit, novelty). Null = the weights are the owner's.</summary>
    public List<int>? OwnerWeights { get; set; }

    /// <summary>Day 12: sites whose news is never used, and (when not empty) the only sites that may be used.</summary>
    public List<string> BlockedSites { get; set; } = [];
    public List<string> AllowedSites { get; set; } = [];

    public int[] Weights() => [WeightRecency, WeightSources, WeightDepth, WeightFit, WeightNovelty];
    public void SetWeights(IReadOnlyList<int> w) => (WeightRecency, WeightSources, WeightDepth, WeightFit, WeightNovelty) = (w[0], w[1], w[2], w[3], w[4]);
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
