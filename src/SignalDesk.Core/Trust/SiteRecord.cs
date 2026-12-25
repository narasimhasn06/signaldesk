namespace SignalDesk.Core.Trust;

/// <summary>What Echo knows about a site before reading it: official (speaks for the maker), known outlet, or a discussion page.</summary>
public static class SiteRecord
{
    private static readonly HashSet<string> Official = new(StringComparer.OrdinalIgnoreCase)
    {
        "openai.com", "anthropic.com", "claude.com", "deepmind.google", "blog.google", "ai.google.dev", "cloud.google.com", "research.google",
        "developers.googleblog.com", "huggingface.co", "ai.meta.com", "about.fb.com", "engineering.fb.com", "nvidia.com", "microsoft.com",
        "github.blog", "github.com", "gitlab.com", "aws.amazon.com", "aboutamazon.com", "amazon.science", "apple.com", "mistral.ai", "x.ai",
        "cohere.com", "perplexity.ai", "deepseek.com", "qwen.ai", "arxiv.org", "nist.gov", "europa.eu", "gov.in", "gov.uk", "whitehouse.gov",
        "n8n.io", "vercel.com", "cloudflare.com", "metr.org", "aisi.gov.uk",
    };

    private static readonly HashSet<string> Outlets = new(StringComparer.OrdinalIgnoreCase)
    {
        "reuters.com", "apnews.com", "bbc.com", "bbc.co.uk", "ft.com", "wsj.com", "nytimes.com", "washingtonpost.com", "bloomberg.com", "economist.com",
        "theguardian.com", "cnbc.com", "axios.com", "politico.com", "theverge.com", "techcrunch.com", "arstechnica.com", "technologyreview.com",
        "wired.com", "theregister.com", "zdnet.com", "venturebeat.com", "theinformation.com", "404media.co", "theatlantic.com", "engadget.com",
        "infoq.com", "spectrum.ieee.org", "nature.com", "science.org", "simonwillison.net", "thehindu.com", "indianexpress.com", "livemint.com",
        "economictimes.indiatimes.com", "business-standard.com", "9to5google.com", "9to5mac.com", "bleepingcomputer.com",
    };

    private static readonly HashSet<string> Discussions = new(StringComparer.OrdinalIgnoreCase)
    {
        "news.ycombinator.com", "reddit.com", "x.com", "twitter.com", "youtube.com", "youtu.be", "tiktok.com", "instagram.com", "facebook.com",
        "linkedin.com", "threads.net", "bsky.app", "lobste.rs", "quora.com", "discord.com", "t.me", "producthunt.com",
    };

    /// <summary>Anyone can publish here: the page can be the original source, but the site itself vouches for nothing.</summary>
    private static readonly HashSet<string> OpenHosts = new(StringComparer.OrdinalIgnoreCase) { "github.com", "gitlab.com", "huggingface.co", "arxiv.org" };

    /// <summary>An official site or an established outlet whose name stands behind what it publishes.</summary>
    public static bool HasRecord(string host) => (IsOfficial(host) || IsKnownOutlet(host)) && !Matches(OpenHosts, host);

    public static bool IsOfficial(string host) => Matches(Official, host);
    public static bool IsKnownOutlet(string host) => Matches(Outlets, host);
    public static bool IsDiscussion(string host) => Matches(Discussions, host);

    /// <summary>"blogs.nvidia.com" and "nvidia.com" are one publisher: only different publishers confirm each other.</summary>
    public static string Publisher(string host)
    {
        var labels = Clean(host).Split('.');
        if (labels.Length <= 2) return Clean(host);
        var second = labels[^2];
        var take = labels[^1].Length == 2 && second is ("co" or "com" or "org" or "gov" or "ac" or "net") ? 3 : 2;
        return string.Join('.', labels[^Math.Min(take, labels.Length)..]);
    }

    /// <summary>The name a reader knows: "GitHub", "The Verge"; otherwise the site's address.</summary>
    public static string Name(string host) => Publisher(host) switch
    {
        "github.com" => "GitHub", "openai.com" => "OpenAI", "anthropic.com" => "Anthropic", "theverge.com" => "The Verge",
        "techcrunch.com" => "TechCrunch", "arstechnica.com" => "Ars Technica", "technologyreview.com" => "MIT Technology Review",
        "huggingface.co" => "Hugging Face", "nvidia.com" => "NVIDIA", "arxiv.org" => "arXiv", "reuters.com" => "Reuters",
        "simonwillison.net" => "Simon Willison", "wired.com" => "WIRED", "microsoft.com" => "Microsoft", "deepmind.google" => "Google DeepMind",
        "blog.google" => "Google", "bloomberg.com" => "Bloomberg", _ => Clean(host),
    };

    private static bool Matches(HashSet<string> set, string host)
    {
        var h = Clean(host);
        while (true)
        {
            if (set.Contains(h)) return true;
            var dot = h.IndexOf('.');
            if (dot < 0 || h.IndexOf('.', dot + 1) < 0) return false;
            h = h[(dot + 1)..];
        }
    }

    private static string Clean(string host)
    {
        var h = host.Trim().TrimEnd('.').ToLowerInvariant();
        return h.StartsWith("www.", StringComparison.Ordinal) ? h[4..] : h;
    }
}
