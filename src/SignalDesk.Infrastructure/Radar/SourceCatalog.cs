using SignalDesk.Core.Domain;

namespace SignalDesk.Infrastructure.Radar;

/// <summary>
/// The default sources every workspace starts with (checked 22 Dec 2026). Anthropic, Meta AI and Microsoft publish
/// no working RSS feed, so the Gemini grounded search covers them. Owners can change all of this in Settings.
/// </summary>
public static class SourceCatalog
{
    public const string GitHubSince = "{since}";

    private sealed record Def(string Name, SourceKind Kind, SourceCategory Category, string Url, int Weight, bool AiOnly = false);

    private static readonly Def[] Defaults =
    [
        // Vendor blogs
        new("OpenAI News", SourceKind.Rss, SourceCategory.Vendor, "https://openai.com/news/rss.xml", 5),
        new("Google DeepMind", SourceKind.Rss, SourceCategory.Vendor, "https://deepmind.google/blog/rss.xml", 5),
        new("Google AI (The Keyword)", SourceKind.Rss, SourceCategory.Vendor, "https://blog.google/innovation-and-ai/technology/ai/rss/", 4),
        new("Hugging Face blog", SourceKind.Rss, SourceCategory.Vendor, "https://huggingface.co/blog/feed.xml", 4),
        new("NVIDIA blog", SourceKind.Rss, SourceCategory.Vendor, "https://blogs.nvidia.com/feed/", 3, AiOnly: true),
        new("Meta AI research (Engineering at Meta)", SourceKind.Rss, SourceCategory.Vendor, "https://engineering.fb.com/category/ai-research/feed/", 3),
        // News
        new("TechCrunch AI", SourceKind.Rss, SourceCategory.News, "https://techcrunch.com/category/artificial-intelligence/feed/", 4),
        new("The Verge AI", SourceKind.Rss, SourceCategory.News, "https://www.theverge.com/rss/ai-artificial-intelligence/index.xml", 3),
        new("MIT Technology Review AI", SourceKind.Rss, SourceCategory.News, "https://www.technologyreview.com/topic/artificial-intelligence/feed", 4),
        new("Ars Technica AI", SourceKind.Rss, SourceCategory.News, "https://arstechnica.com/ai/feed/", 3),
        // Developer signal
        new("Simon Willison", SourceKind.Rss, SourceCategory.Developer, "https://simonwillison.net/atom/everything/", 4, AiOnly: true),
        new("Hacker News (AI)", SourceKind.HackerNews, SourceCategory.Developer, "https://hacker-news.firebaseio.com/v0/topstories.json", 3, AiOnly: true),
        new("GitHub: new LLM repos", SourceKind.GitHubTrending, SourceCategory.Developer,
            $"https://api.github.com/search/repositories?q=topic:llm+created:>={GitHubSince}&sort=stars&order=desc&per_page=15", 2),
        new("GitHub: new AI agent repos", SourceKind.GitHubTrending, SourceCategory.Developer,
            $"https://api.github.com/search/repositories?q=topic:ai-agents+created:>={GitHubSince}&sort=stars&order=desc&per_page=15", 2),
        // Search
        new("Gemini grounded search", SourceKind.GroundedSearch, SourceCategory.Search, "", 4),
    ];

    public static IEnumerable<Source> For(Guid workspaceId, DateTime now) =>
        Defaults.Select(d => new Source
        {
            WorkspaceId = workspaceId,
            Name = d.Name,
            Kind = d.Kind,
            Category = d.Category,
            Url = d.Url,
            Weight = d.Weight,
            RequireAiKeywords = d.AiOnly,
            Enabled = true,
            CreatedAt = now,
        });
}
