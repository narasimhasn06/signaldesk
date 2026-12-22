using SignalDesk.Core.Domain;

namespace SignalDesk.Core.Brand;

/// <summary>What a brand profile save sends.</summary>
public sealed record BrandProfileInput(
    string? Voice,
    string? Audience,
    int ToneFormal,
    int ToneTechnical,
    int ToneOpinion,
    IReadOnlyList<string>? BannedWords,
    IReadOnlyList<string>? DefaultHashtags,
    IReadOnlyList<string>? Languages,
    // Day 3: optional, so older clients that don't send it leave the stored list as it is.
    IReadOnlyList<string>? BannedTopics = null);

/// <summary>The checks the API applies before a brand profile is saved. The web form shows the same limits.</summary>
public static class BrandProfileRules
{
    public const int MaxTextLength = 300;
    public const int MaxBannedWords = 30;
    public const int MaxBannedTopics = 30;
    public const int MaxHashtags = 10;
    public const int MaxWordLength = 40;
    public static readonly IReadOnlyList<string> SupportedLanguages = ["en", "kn", "hi"];

    /// <summary>Trims text, drops empty and duplicate entries (ignoring case) and lower-cases codes.</summary>
    public static BrandProfileInput Normalize(BrandProfileInput input) => input with
    {
        Voice = (input.Voice ?? "").Trim(),
        Audience = (input.Audience ?? "").Trim(),
        BannedWords = Clean(input.BannedWords, lower: true),
        DefaultHashtags = Clean(input.DefaultHashtags, lower: false),
        Languages = Clean(input.Languages, lower: true),
        BannedTopics = input.BannedTopics is null ? null : Clean(input.BannedTopics, lower: true),
    };

    /// <summary>Field name → problems. Empty when the input can be saved. Call on normalized input.</summary>
    public static Dictionary<string, string[]> Validate(BrandProfileInput input)
    {
        var errors = new Dictionary<string, List<string>>();
        void Add(string field, string message)
        {
            if (!errors.TryGetValue(field, out var list)) errors[field] = list = [];
            list.Add(message);
        }

        var voice = input.Voice ?? "";
        var audience = input.Audience ?? "";
        if (voice.Length == 0) Add("voice", "Describe the brand voice.");
        if (voice.Length > MaxTextLength) Add("voice", $"Keep the voice under {MaxTextLength} characters.");
        if (audience.Length == 0) Add("audience", "Describe the audience.");
        if (audience.Length > MaxTextLength) Add("audience", $"Keep the audience under {MaxTextLength} characters.");

        foreach (var (field, value) in new[] { ("toneFormal", input.ToneFormal), ("toneTechnical", input.ToneTechnical), ("toneOpinion", input.ToneOpinion) })
            if (value is < 0 or > 100) Add(field, "Use a value from 0 to 100.");

        var banned = input.BannedWords ?? [];
        if (banned.Count > MaxBannedWords) Add("bannedWords", $"Use at most {MaxBannedWords} banned words.");
        if (banned.Any(w => w.Length > MaxWordLength)) Add("bannedWords", $"Each banned word must be under {MaxWordLength} characters.");

        var topics = input.BannedTopics ?? [];
        if (topics.Count > MaxBannedTopics) Add("bannedTopics", $"Use at most {MaxBannedTopics} banned topics.");
        if (topics.Any(t => t.Length > MaxWordLength)) Add("bannedTopics", $"Each banned topic must be under {MaxWordLength} characters.");

        var tags = input.DefaultHashtags ?? [];
        if (tags.Count > MaxHashtags) Add("defaultHashtags", $"Use at most {MaxHashtags} hashtags.");
        foreach (var tag in tags.Where(t => !IsHashtag(t)))
            Add("defaultHashtags", $"\"{tag}\" is not a hashtag: start with # and use letters, numbers or _ only.");

        var languages = input.Languages ?? [];
        if (languages.Count == 0) Add("languages", "Pick at least one language.");
        foreach (var code in languages.Where(c => !SupportedLanguages.Contains(c)))
            Add("languages", $"\"{code}\" is not supported. Use en, kn or hi.");

        return errors.ToDictionary(e => e.Key, e => e.Value.ToArray());
    }

    /// <summary>Copies normalized, valid input onto the stored profile.</summary>
    public static void Apply(BrandProfile profile, BrandProfileInput input, Guid? userId, DateTime now)
    {
        profile.Voice = input.Voice ?? "";
        profile.Audience = input.Audience ?? "";
        profile.ToneFormal = input.ToneFormal;
        profile.ToneTechnical = input.ToneTechnical;
        profile.ToneOpinion = input.ToneOpinion;
        profile.BannedWords = [.. input.BannedWords ?? []];
        profile.DefaultHashtags = [.. input.DefaultHashtags ?? []];
        profile.Languages = [.. input.Languages ?? []];
        if (input.BannedTopics is not null) profile.BannedTopics = [.. input.BannedTopics];
        profile.UpdatedAt = now;
        profile.UpdatedBy = userId;
    }

    public static bool IsHashtag(string tag) =>
        tag.Length is >= 2 and <= MaxWordLength && tag[0] == '#' && tag.Skip(1).All(c => char.IsLetterOrDigit(c) || c == '_');

    private static List<string> Clean(IReadOnlyList<string>? items, bool lower)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in items ?? [])
        {
            var item = (raw ?? "").Trim();
            if (lower) item = item.ToLowerInvariant();
            if (item.Length > 0 && seen.Add(item)) result.Add(item);
        }
        return result;
    }
}
