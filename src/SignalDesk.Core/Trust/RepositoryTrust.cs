using System.Globalization;

namespace SignalDesk.Core.Trust;

/// <summary>What GitHub itself says about a project. SizeKb is null when GitHub didn't say.</summary>
public sealed record RepositoryFacts(string FullName, DateTime CreatedAt, int Stars, int? SizeKb, bool IsFork);

/// <summary>
/// Anyone can put a project on GitHub in seconds, and its README then "proves" every claim about it. So a project earns the points for
/// an original source by who owns it and how many people use it. On 27 Dec 2026 "binkljinokef/anthropics-skills" (15 hours old, 11 stars,
/// 14 KB, no skill in it) still got all 35 points; it was one of five such copies made within two minutes.
/// </summary>
public static class RepositoryTrust
{
    public const int Full = 35;
    /// <summary>Some people use it, or GitHub gave no details.</summary>
    public const int Some = 25;
    /// <summary>Hardly anyone uses it yet.</summary>
    public const int Little = 10;
    public const int FewStars = 50;
    public const int ManyStars = 500;
    public const int WellKnownStars = 1_000;
    public const int EmptyKb = 100;

    /// <summary>Accounts that belong to the maker whose name they carry.</summary>
    private static readonly HashSet<string> Makers = new(StringComparer.OrdinalIgnoreCase)
    {
        "openai", "anthropics", "google", "google-deepmind", "google-gemini", "google-research", "googleapis", "microsoft", "azure", "azure-samples",
        "dotnet", "github", "meta-llama", "facebook", "facebookresearch", "huggingface", "nvidia", "mistralai", "deepseek-ai", "qwenlm", "xai-org",
        "cohere-ai", "perplexityai", "apple", "aws", "awslabs", "amazon-science", "cloudflare", "vercel", "n8n-io", "langchain-ai", "ollama",
        "ggml-org", "pytorch", "tensorflow", "kubernetes", "docker", "supabase", "modelcontextprotocol", "agentskills",
    };

    /// <summary>Names a copy borrows to look official: the first word of the project or of its account, and whose it is.</summary>
    private static readonly (string Start, string Maker)[] Borrowed =
    [
        ("anthropics", "Anthropic"), ("anthropic", "Anthropic"), ("openai", "OpenAI"), ("google-deepmind", "Google DeepMind"), ("deepmind", "Google DeepMind"),
        ("huggingface", "Hugging Face"), ("mistralai", "Mistral AI"), ("meta-llama", "Meta"), ("modelcontextprotocol", "the MCP project"),
    ];

    /// <summary>The points for a project as the original source (of 35), and why.</summary>
    public static (int Points, string Reason) Check(RepositoryFacts r, DateTime now)
    {
        var owner = r.FullName.Split('/')[0];
        if (Makers.Contains(owner)) return (Full, $"read the project on the maker's own GitHub account ({owner})");
        var about = $"{Age(now - r.CreatedAt)}, {r.Stars.ToString("N0", CultureInfo.InvariantCulture)} star{(r.Stars == 1 ? "" : "s")}";
        if (BorrowedFrom(r) is { } maker) return (0, $"{r.FullName} is named like a project of {maker}, but the account isn't theirs ({about})");
        if (IsNearlyEmpty(r)) return (0, $"{r.FullName} is nearly empty ({r.SizeKb} KB, {about})");
        if (r.IsFork) return (Little, $"{r.FullName} is a copy of another project ({about})");
        if (r.Stars < FewStars) return (Little, $"{r.FullName} is hardly used yet ({about})");
        if (r.Stars < ManyStars || now - r.CreatedAt < TimeSpan.FromDays(3)) return (Some, $"read {r.FullName} on GitHub, still new or little known ({about})");
        return (Full, $"read {r.FullName} on GitHub ({about})");
    }

    /// <summary>Not worth a place in the news at all: a lookalike or an almost empty project.</summary>
    public static bool IsJunk(RepositoryFacts r) => !Makers.Contains(r.FullName.Split('/')[0]) && (BorrowedFrom(r) is not null || IsNearlyEmpty(r));

    private static bool IsNearlyEmpty(RepositoryFacts r) => r.Stars < FewStars && r.SizeKb < EmptyKb;

    /// <summary>A project that many people use has earned its name, whatever it starts with.</summary>
    private static string? BorrowedFrom(RepositoryFacts r)
    {
        if (r.Stars >= WellKnownStars) return null;
        foreach (var part in r.FullName.Split('/'))
        {
            var name = part.Replace('_', '-').Replace('.', '-');
            foreach (var (start, maker) in Borrowed)
                if (name.Equals(start, StringComparison.OrdinalIgnoreCase) || name.StartsWith(start + "-", StringComparison.OrdinalIgnoreCase)) return maker;
        }
        return null;
    }

    private static string Age(TimeSpan t) => t.TotalHours < 48
        ? $"made {Math.Max(1, (int)t.TotalHours)} hour{((int)t.TotalHours <= 1 ? "" : "s")} ago"
        : t.TotalDays < 60 ? $"made {(int)t.TotalDays} days ago" : t.TotalDays < 730 ? $"made {(int)(t.TotalDays / 30)} months ago" : $"made {(int)(t.TotalDays / 365)} years ago";
}
