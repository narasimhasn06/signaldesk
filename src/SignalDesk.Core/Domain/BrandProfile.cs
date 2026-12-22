namespace SignalDesk.Core.Domain;

/// <summary>How a workspace sounds: Echo writes every draft from this.</summary>
public sealed class BrandProfile
{
    public Guid WorkspaceId { get; set; }
    public Workspace? Workspace { get; set; }

    public string Voice { get; set; } = "";
    public string Audience { get; set; } = "";
    /// <summary>0 = casual, 100 = formal.</summary>
    public int ToneFormal { get; set; } = 50;
    /// <summary>0 = plain, 100 = technical.</summary>
    public int ToneTechnical { get; set; } = 50;
    /// <summary>0 = neutral, 100 = opinionated.</summary>
    public int ToneOpinion { get; set; } = 50;
    public List<string> BannedWords { get; set; } = [];
    /// <summary>Day 3: news about these topics is dropped by the radar (matched as whole words in title and summary).</summary>
    public List<string> BannedTopics { get; set; } = [];
    public List<string> DefaultHashtags { get; set; } = [];
    /// <summary>Language codes: en, kn, hi.</summary>
    public List<string> Languages { get; set; } = ["en"];

    // Day 6: the presenter of the workspace's Shorts.
    /// <summary>ElevenLabs voice id (the cloned voice for the real workspace, a library voice for the others).</summary>
    public string VoiceId { get; set; } = "";
    public AvatarEngine AvatarEngine { get; set; } = AvatarEngine.VoiceOnly;
    /// <summary>Recorded base clips (file names in the base-clips folder) the face parts are cut from.</summary>
    public List<string> BaseClips { get; set; } = [];
    /// <summary>"LLM=L L M": how the voice should say a word it gets wrong. Applied as whole words before text to speech.</summary>
    public List<string> Pronunciations { get; set; } = [];

    // Day 7: the finished Short.
    /// <summary>Language the Short is spoken and captioned in: en, hi or kn. Not English: the script is translated first.</summary>
    public string ShortLanguage { get; set; } = "en";
    /// <summary>Accent colour of the Short's top bar, card numbers and caption highlight ("#0F766E").</summary>
    public string AccentColor { get; set; } = "";
    /// <summary>End screen (the subscribe slide): title, line under it, and the channel handles shown below the button.</summary>
    public string EndTitle { get; set; } = "";
    public string EndSubtitle { get; set; } = "";
    public string YouTubeHandle { get; set; } = "";
    public string InstagramHandle { get; set; } = "";

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedBy { get; set; }
}
