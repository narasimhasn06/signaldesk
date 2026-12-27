namespace SignalDesk.Infrastructure.Topics;

/// <summary>Day 4 topic settings that are the same for every workspace (section "Topics").</summary>
public sealed class TopicsOptions
{
    public const string Section = "Topics";
    /// <summary>Cosine similarity at or above which two news items are the same story.</summary>
    public double ClusterThreshold { get; set; } = 0.80;
    /// <summary>Without embeddings: shared key words (Jaccard) at or above which two titles are the same story.</summary>
    public double TitleClusterThreshold { get; set; } = 0.5;
    /// <summary>Cosine at or above which a topic counts as "like" an earlier one (novelty penalty).</summary>
    public double NoveltyThreshold { get; set; } = 0.85;
    public int EmbeddingDimensions { get; set; } = 768;
    /// <summary>News from this many hours back is grouped.</summary>
    public int WindowHours { get; set; } = 48;
    public int MaxItems { get; set; } = 300;
    /// <summary>How many of the best pre-scored topics the Gemini judge rates for technical depth.</summary>
    public int JudgeCandidates { get; set; } = 15;
    /// <summary>How many of the most interesting topics Echo reads in full before choosing the cards.</summary>
    public int ResearchCandidates { get; set; } = 10;
    /// <summary>How many of those may be plain GitHub repositories.</summary>
    public int ResearchRepositories { get; set; } = 3;
    /// <summary>How many topics per build may get a Google Search for other reports (Google gives 5,000 searches a month free).</summary>
    public int SearchCandidates { get; set; } = 6;
    /// <summary>The longest that reading may take per workspace (n8n waits five minutes for all of them).</summary>
    public int ResearchSeconds { get; set; } = 70;
    /// <summary>Topics kept per build besides the cards, for the "all candidates" view.</summary>
    public int KeepCandidates { get; set; } = 30;
    /// <summary>Telegram Combine: how long the first tap waits for the second.</summary>
    public int CombineWaitMinutes { get; set; } = 10;
}
