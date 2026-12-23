using System.Net;
using System.Net.Http.Json;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

public class IntegrationStatusRulesTests
{
    private static IReadOnlyList<IntegrationState> Empty(string provider = "gemini") =>
        IntegrationStatus.From(new AiOptions { Provider = provider }, new ElevenLabsOptions(), new TelegramOptions(),
            new LinkedInOptions(), new YouTubeOptions(), new InstagramOptions(), new R2Options());

    [Fact]
    public void Nothing_is_configured_without_keys_and_the_missing_env_names_are_listed()
    {
        var states = Empty();
        Assert.Equal(7, states.Count);
        Assert.All(states, s => Assert.False(s.Configured));
        Assert.Contains("GEMINI_API_KEY", states.Single(s => s.Name == "Gemini").Missing);
        Assert.Equal(new[] { "TELEGRAM_BOT_TOKEN", "TELEGRAM_OWNER_CHAT_ID" }, states.Single(s => s.Name == "Telegram").Missing);
        Assert.Contains("R2_PUBLIC_BASE_URL", states.Single(s => s.Name == "Cloudflare R2").Missing);
        Assert.Equal(new[] { "INSTAGRAM_ACCESS_TOKEN", "INSTAGRAM_USER_ID" }, states.Single(s => s.Name == "Instagram").Missing);
    }

    [Fact]
    public void Instagram_needs_the_unified_login_token_and_user_id_but_not_the_meta_app_secret()
    {
        var states = IntegrationStatus.From(new AiOptions(), new ElevenLabsOptions(), new TelegramOptions(),
            new LinkedInOptions(), new YouTubeOptions(),
            new InstagramOptions { AccessToken = "token", UserId = "17841400000000000" }, new R2Options());
        Assert.True(states.Single(s => s.Name == "Instagram").Configured);
    }

    [Fact]
    public void A_service_is_configured_only_when_every_key_is_set()
    {
        var states = IntegrationStatus.From(new AiOptions(), new ElevenLabsOptions(),
            new TelegramOptions { BotToken = "x" },                       // chat id still missing
            new LinkedInOptions { ClientId = "id", ClientSecret = "secret" },
            new YouTubeOptions(), new InstagramOptions(), new R2Options());
        Assert.False(states.Single(s => s.Name == "Telegram").Configured);
        Assert.True(states.Single(s => s.Name == "LinkedIn").Configured);
        Assert.Empty(states.Single(s => s.Name == "LinkedIn").Missing);
    }

    [Fact]
    public void An_unknown_ai_provider_is_not_configured_even_with_a_key()
    {
        var states = IntegrationStatus.From(new AiOptions { Provider = "other", Gemini = { ApiKey = "k" } }, new ElevenLabsOptions(),
            new TelegramOptions(), new LinkedInOptions(), new YouTubeOptions(), new InstagramOptions(), new R2Options());
        var gemini = states.Single(s => s.Name == "Gemini");
        Assert.False(gemini.Configured);
        Assert.Contains("not supported", gemini.Note);
    }

    [Fact]
    public void Defaults_point_at_the_local_callbacks_and_the_media_bucket()
    {
        Assert.Equal("http://localhost:8092/api/channels/linkedin/callback", new LinkedInOptions().RedirectUri);
        Assert.Equal("http://localhost:8092/api/channels/youtube/callback", new YouTubeOptions().RedirectUri);
        Assert.StartsWith("https://", new InstagramOptions().RedirectUri);
        Assert.Equal("signaldesk-media", new R2Options().Bucket);
        Assert.Equal("https://abc.r2.cloudflarestorage.com", new R2Options { AccountId = "abc" }.ServiceUrl);
    }
}

[Collection(ApiCollection.Name)]
public class IntegrationEndpointTests(ApiFactory factory)
{
    public sealed record StateBody(string Name, bool Configured, List<string> Missing, string? Note);

    [Fact]
    public async Task Status_needs_sign_in()
    {
        var res = await factory.CreateClient().GetAsync("/api/integrations/status");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Owner_sees_which_services_are_set_without_any_key_value()
    {
        var client = await factory.SignedInClientAsync(DemoSeeder.OwnerEmail);
        var res = await client.GetAsync("/api/integrations/status");
        res.EnsureSuccessStatusCode();
        var raw = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain(ApiFactory.FakeElevenLabsKey, raw);

        var states = await res.Content.ReadFromJsonAsync<List<StateBody>>();
        Assert.True(states!.Single(s => s.Name == "ElevenLabs").Configured);
        Assert.False(states!.Single(s => s.Name == "Telegram").Configured);
    }

    [Fact]
    public async Task Demo_viewer_cannot_see_the_status()
    {
        var client = await factory.SignedInClientAsync(DemoSeeder.DemoEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/integrations/status")).StatusCode);
    }
}
