namespace SignalDesk.Infrastructure.Integrations;

// Typed settings for every outside service SignalDesk talks to (Day 2).
// Values come from .env through docker-compose.yml (e.g. GEMINI_API_KEY -> Ai__Gemini__ApiKey).
// None of them is required to start the app: a missing key only switches that feature off,
// and GET /api/integrations/status says which keys are still missing. See docs/setup-accounts.md.

/// <summary>Which text model Echo writes and searches with. Gemini only for now.</summary>
public sealed class AiOptions
{
    public const string Section = "Ai";
    public string Provider { get; set; } = "gemini";
    public GeminiOptions Gemini { get; set; } = new();
}

public sealed class GeminiOptions
{
    public string ApiKey { get; set; } = "";
    /// <summary>Model id from Google AI Studio. Grounding with Google Search on Gemini 3 models needs the paid tier.</summary>
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    /// <summary>Day 4: text embeddings for grouping news into topics.</summary>
    public string EmbeddingModel { get; set; } = "gemini-embedding-001";

    // Day 11: what the timesheet counts with (gemini-3.5-flash-lite, paid tier, standard, Dec 2026). Change them with the model.
    public decimal InputUsdPerMillion { get; set; } = 0.30m;
    /// <summary>Thinking tokens included.</summary>
    public decimal OutputUsdPerMillion { get; set; } = 2.50m;
    public int FreeSearchesPerMonth { get; set; } = 5000;
    public decimal UsdPerThousandSearches { get; set; } = 14m;

    /// <summary>
    /// Writes the drafts and the topic cards. The small model above reads and sorts hundreds of stories a day; it was too weak to write
    /// (28 Dec 2026). Empty = use Model.
    /// </summary>
    public string WriterModel { get; set; } = "gemini-4-hydrogen";
    /// <summary>The final editor: one careful look at every pack. Empty = use WriterModel.</summary>
    public string EditorModel { get; set; } = "gemini-4-neon";
    /// <summary>USD per million tokens (input, output) of the models above, paid tier, December 2026.</summary>
    public Dictionary<string, decimal[]> Prices { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gemini-4-hydrogen"] = [1.50m, 7.50m], ["gemini-4-neon"] = [3m, 15m], ["gemini-4-carbon"] = [4m, 20m], ["gemini-helium"] = [1.50m, 7.50m],
    };

    /// <summary>What a call on this model costs more than the same tokens on the everyday model.</summary>
    public decimal ExtraUsd(string model, long tokensIn, long tokensOut) => !Prices.TryGetValue(model, out var p) || p.Length < 2 ? 0
        : (tokensIn * (p[0] - InputUsdPerMillion) + tokensOut * (p[1] - OutputUsdPerMillion)) / 1_000_000m;

    public decimal Usd(long tokensIn, long tokensOut) => Math.Round((tokensIn * InputUsdPerMillion + tokensOut * OutputUsdPerMillion) / 1_000_000m, 4);

    /// <summary>Searches beyond the month's free ones are billed.</summary>
    public decimal SearchUsd(int alreadyThisMonth, int count) =>
        Math.Round(Math.Clamp(alreadyThisMonth + count - FreeSearchesPerMonth, 0, count) * UsdPerThousandSearches / 1000m, 4);
}

/// <summary>
/// ElevenLabs: the cloned voice reads each script (text to speech), then Eleven Lipsync re-mouths a
/// recorded base clip to that audio. Both bill the ElevenLabs plan's credits.
/// </summary>
public sealed class ElevenLabsOptions
{
    public const string Section = "ElevenLabs";
    public string ApiKey { get; set; } = "";
    public string BaseUrl { get; set; } = "https://api.elevenlabs.io";
    public string TtsModel { get; set; } = "eleven_multilingual_v2";
    public string LipsyncModel { get; set; } = "eleven_lipsync_v1";
    /// <summary>Day 6 cost estimate: text to speech on eleven_multilingual_v2 is about 1 credit per character.</summary>
    public double TtsCreditsPerCharacter { get; set; } = 1.0;
    /// <summary>Measured on Day 2: Eleven Lipsync ≈ 270 credits per second of video sent.</summary>
    // Measured on the account on Day 6 (two renders): about 107-134 credits per second of face video.
    public double LipsyncCreditsPerSecond { get; set; } = 135;
    /// <summary>Starter plan: US$5 for 30,000 credits a month.</summary>
    public decimal UsdPerCredit { get; set; } = 0.000167m;
}

/// <summary>Echo's Telegram bot. Only the owner chat id may act on topic cards (Day 4).</summary>
public sealed class TelegramOptions
{
    public const string Section = "Telegram";
    public string BotToken { get; set; } = "";
    public string OwnerChatId { get; set; } = "";
    /// <summary>
    /// Day 4: how button taps reach the API. "polling" (local: the API asks Telegram for updates), "webhook" (deployed:
    /// Telegram calls POST /api/channels/hooks/telegram) or "off".
    /// </summary>
    public string UpdatesMode { get; set; } = "polling";
    /// <summary>Telegram sends it in X-Telegram-Bot-Api-Secret-Token on every webhook call; other calls are refused.</summary>
    public string WebhookSecret { get; set; } = "";
    public string ApiBaseUrl { get; set; } = "https://api.telegram.org";
}

public sealed class LinkedInOptions
{
    public const string Section = "LinkedIn";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string RedirectUri { get; set; } = "http://localhost:8092/api/channels/linkedin/callback";
    /// <summary>Day 5: OpenID Connect (who the member is) and Share on LinkedIn (post as the member).</summary>
    public string Scopes { get; set; } = "openid profile w_member_social";
    /// <summary>LinkedIn's REST API version header (YYYYMM). Versions are retired about a year after release.</summary>
    public string ApiVersion { get; set; } = "202605";
    public string AuthBaseUrl { get; set; } = "https://www.linkedin.com";
    public string ApiBaseUrl { get; set; } = "https://api.linkedin.com";
}

/// <summary>Google OAuth client for the YouTube Data API v3 (upload + read).</summary>
public sealed class YouTubeOptions
{
    public const string Section = "YouTube";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string RedirectUri { get; set; } = "http://localhost:8092/api/channels/youtube/callback";
    /// <summary>
    /// Day 9: upload Shorts (youtube.upload), read the channel, playlists and the uploaded videos' status (youtube.readonly),
    /// and add uploads to the chosen playlist (youtube: playlistItems.insert accepts no narrower scope).
    /// </summary>
    public string Scopes { get; set; } = "https://www.googleapis.com/auth/youtube.upload https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/youtube";

    /// <summary>The scope that playlists need; a connection made before it was added must reconnect.</summary>
    public const string ManageScope = "https://www.googleapis.com/auth/youtube";

    public static bool CanManage(string? grantedScopes) => (grantedScopes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(ManageScope);
    public string AuthBaseUrl { get; set; } = "https://accounts.google.com";
    public string TokenUrl { get; set; } = "https://oauth2.googleapis.com/token";
    public string RevokeUrl { get; set; } = "https://oauth2.googleapis.com/revoke";
    public string ApiBaseUrl { get; set; } = "https://www.googleapis.com";
    /// <summary>
    /// While the Google sign-in screen is in Testing, Google ends the connection after 7 days. 0 = no expiry
    /// (set it once the app is published in Google Auth Platform → Audience).
    /// </summary>
    public int RefreshTokenDays { get; set; } = 7;
    /// <summary>Guard: API uploads per workspace in any 24 hours, so a mistake can't flood the channel (the project allows 100 a day).</summary>
    public int MaxUploadsPerDay { get; set; } = 3;
    /// <summary>Day 13: the same guard for the owner's own videos, which are approved one by one.</summary>
    public int MaxOwnUploadsPerDay { get; set; } = 10;
    public string CategoryId { get; set; } = "28";
    /// <summary>
    /// False until Google's YouTube API audit passes: YouTube then keeps every API upload private, whatever is asked.
    /// </summary>
    public bool Audited { get; set; }
}

/// <summary>Instagram API with Instagram Login (Business Login for Instagram): no Facebook Page needed.</summary>
public sealed class InstagramOptions
{
    public const string Section = "Instagram";
    /// <summary>
    /// Meta now gives new apps only "API setup with Unified login": a login configuration issues a
    /// system-user access token that never expires. SignalDesk publishes with that token for one IG user id.
    /// </summary>
    public string AccessToken { get; set; } = "";
    /// <summary>The Instagram professional account id (17841...) shown next to the account in the App Dashboard.</summary>
    public string UserId { get; set; } = "";
    /// <summary>Optional: the Meta app id and secret (App settings > Basic), used only to debug or inspect tokens.</summary>
    public string AppId { get; set; } = "";
    public string AppSecret { get; set; } = "";
    public string GraphBaseUrl { get; set; } = "https://graph.facebook.com";
    /// <summary>Day 10: the Graph API version every call names (Meta supports each version for about two years).</summary>
    public string GraphVersion { get; set; } = "v25.0";
    /// <summary>Day 10: Meta processes the Reel before it can be published; the container's status is read this often...</summary>
    public int PollSeconds { get; set; } = 5;
    /// <summary>...for at most this long (Meta lets a container live 24 hours; a Short is usually ready in under a minute).</summary>
    public int MaxWaitSeconds { get; set; } = 600;
    /// <summary>Day 10: sets is_ai_generated=true (Instagram's "AI info" label) on every Reel. Echo's Shorts use an AI avatar and voice.</summary>
    public bool AiLabel { get; set; } = true;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(AccessToken) && !string.IsNullOrWhiteSpace(UserId);
    /// <summary>Meta wants an https redirect, so this points at the deployed API (Day 10).</summary>
    public string RedirectUri { get; set; } = "https://api.signaldesk.narasimhasn.com/api/channels/instagram/callback";
}

/// <summary>Cloudflare R2 (S3-compatible) for rendered media. Instagram fetches videos from PublicBaseUrl.</summary>
public sealed class R2Options
{
    public const string Section = "R2";
    public string AccountId { get; set; } = "";
    public string AccessKeyId { get; set; } = "";
    public string SecretAccessKey { get; set; } = "";
    public string Bucket { get; set; } = "signaldesk-media";
    public string PublicBaseUrl { get; set; } = "";
    public string ServiceUrl => $"https://{AccountId}.r2.cloudflarestorage.com";
}
