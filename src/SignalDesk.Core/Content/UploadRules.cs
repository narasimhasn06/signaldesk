using SignalDesk.Core.Domain;

namespace SignalDesk.Core.Content;

/// <summary>Day 13: what a video of the owner's own needs before it can go out, and what is only worth knowing.</summary>
public static class UploadRules
{
    public const long MaxBytes = 500L * 1024 * 1024;
    /// <summary>Meta's limit for a Reel sent through the API.</summary>
    public const long InstagramMaxBytes = 300L * 1024 * 1024;
    public const int CommentLimit = 500;
    public const int MaxTags = 40;
    /// <summary>Below this YouTube gets the video at its time instead of now-as-private: it wants a publish time a little ahead.</summary>
    public static readonly TimeSpan PublishAtLead = TimeSpan.FromMinutes(20);
    /// <summary>YouTube's assignable categories that fit an owner's channel.</summary>
    public static readonly IReadOnlyDictionary<string, string> Categories = new Dictionary<string, string>
    {
        ["1"] = "Film & Animation", ["22"] = "People & Blogs", ["23"] = "Comedy", ["24"] = "Entertainment", ["25"] = "News & Politics",
        ["26"] = "Howto & Style", ["27"] = "Education", ["28"] = "Science & Technology",
    };

    /// <summary>The file type for a video's name, or null when it isn't a video both channels take.</summary>
    public static string? VideoType(string? fileName) => Path.GetExtension(fileName ?? "").ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".mov" => "video/quicktime",
        _ => null,
    };

    /// <summary>YouTube files a vertical or square video of up to three minutes as a Short.</summary>
    public static bool IsShort(Upload u) => u.Height >= u.Width && u.DurationSeconds is > 0 and <= YouTubeRules.ShortMaxSeconds;

    /// <summary>What is sent to YouTube. A publish time makes the video private until then.</summary>
    public static YouTubeMetadata YouTube(Upload u, string? language, DateTime? publishAt)
    {
        var m = YouTubeRules.Build(u.Title, u.Description, u.Tags, language, u.Privacy, publishAt, u.CategoryId, addShortsTag: false);
        return m with { ContainsSyntheticMedia = u.AiContent == true, MadeForKids = u.MadeForKids };
    }

    /// <summary>What stops this channel, in the order the owner would fix it.</summary>
    public static List<string> Problems(Upload u, ContentChannel channel)
    {
        var list = new List<string>();
        if (!u.Ready) { list.Add("The video file hasn't arrived yet."); return list; }
        if (u.AiContent is null) list.Add("Say whether the video needs the AI label.");
        if (channel == ContentChannel.YouTube)
        {
            if (string.IsNullOrWhiteSpace(u.Title)) list.Add("Write a YouTube title.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(u.Caption)) list.Add("Write an Instagram caption.");
            if (u.Bytes > InstagramMaxBytes) list.Add($"The file is {Mb(u.Bytes)} MB; Instagram takes up to {Mb(InstagramMaxBytes)} MB.");
            list.AddRange(InstagramRules.Problems(u.Caption, u.DurationSeconds, "https://checked.when.sent"));
        }
        return list;
    }

    /// <summary>Things worth knowing that don't stop anything.</summary>
    public static List<string> Hints(Upload u)
    {
        var list = new List<string>();
        if (!u.Ready) return list;
        if (u.ToInstagram && u.Width > u.Height) list.Add("This video is wide: on Instagram it shows small, with empty space above and below.");
        if (u.ThumbnailKey is null) list.Add("No thumbnail: YouTube picks a frame, and Instagram shows the first one.");
        if (u.ToYouTube && u.DurationSeconds > 15 * 60) list.Add("Over 15 minutes: YouTube takes this only from a phone-verified channel.");
        return list;
    }

    public static long Mb(long bytes) => (long)Math.Round(bytes / 1024d / 1024d);
}
