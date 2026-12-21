using Microsoft.Extensions.Options;

namespace SignalDesk.Infrastructure.Integrations;

/// <summary>One outside service: is it set up, and which .env names are still empty. Never carries a value.</summary>
public sealed record IntegrationState(string Name, bool Configured, IReadOnlyList<string> Missing, string? Note = null);

public static class IntegrationStatus
{
    public static readonly string[] SupportedAiProviders = ["gemini"];

    public static IReadOnlyList<IntegrationState> From(AiOptions ai, ElevenLabsOptions elevenLabs, TelegramOptions telegram,
        LinkedInOptions linkedIn, YouTubeOptions youTube, InstagramOptions instagram, R2Options r2)
    {
        var provider = (ai.Provider ?? "").Trim().ToLowerInvariant();
        var aiNote = SupportedAiProviders.Contains(provider)
            ? $"model {ai.Gemini.Model}"
            : $"AI_PROVIDER '{ai.Provider}' is not supported; use gemini";

        return
        [
            State("Gemini", aiNote, ("GEMINI_API_KEY", ai.Gemini.ApiKey)) with
            {
                Configured = SupportedAiProviders.Contains(provider) && Has(ai.Gemini.ApiKey),
            },
            State("ElevenLabs", null, ("ELEVENLABS_API_KEY", elevenLabs.ApiKey)),
            State("Telegram", null, ("TELEGRAM_BOT_TOKEN", telegram.BotToken), ("TELEGRAM_OWNER_CHAT_ID", telegram.OwnerChatId)),
            State("LinkedIn", null, ("LINKEDIN_CLIENT_ID", linkedIn.ClientId), ("LINKEDIN_CLIENT_SECRET", linkedIn.ClientSecret)),
            State("YouTube", null, ("GOOGLE_CLIENT_ID", youTube.ClientId), ("GOOGLE_CLIENT_SECRET", youTube.ClientSecret)),
            State("Instagram", null, ("INSTAGRAM_ACCESS_TOKEN", instagram.AccessToken), ("INSTAGRAM_USER_ID", instagram.UserId)),
            State("Cloudflare R2", r2.Bucket,
                ("R2_ACCOUNT_ID", r2.AccountId), ("R2_ACCESS_KEY_ID", r2.AccessKeyId),
                ("R2_SECRET_ACCESS_KEY", r2.SecretAccessKey), ("R2_PUBLIC_BASE_URL", r2.PublicBaseUrl)),
        ];
    }

    private static IntegrationState State(string name, string? note, params (string EnvName, string? Value)[] keys)
    {
        var missing = keys.Where(k => !Has(k.Value)).Select(k => k.EnvName).ToList();
        return new IntegrationState(name, missing.Count == 0, missing, note);
    }

    private static bool Has(string? value) => !string.IsNullOrWhiteSpace(value);
}

/// <summary>Reads the current settings each time, so a restarted container shows new keys at once.</summary>
public sealed class IntegrationStatusReader(
    IOptionsSnapshot<AiOptions> ai, IOptionsSnapshot<ElevenLabsOptions> elevenLabs, IOptionsSnapshot<TelegramOptions> telegram,
    IOptionsSnapshot<LinkedInOptions> linkedIn, IOptionsSnapshot<YouTubeOptions> youTube,
    IOptionsSnapshot<InstagramOptions> instagram, IOptionsSnapshot<R2Options> r2)
{
    public IReadOnlyList<IntegrationState> Read() =>
        IntegrationStatus.From(ai.Value, elevenLabs.Value, telegram.Value, linkedIn.Value, youTube.Value, instagram.Value, r2.Value);
}
