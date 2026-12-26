using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Radar;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

/// <summary>
/// Runs the API in memory against a real Postgres database named in TEST_DB
/// (scripts/day1-run.ps1 points it at signaldesk_test in the Docker Postgres; CI uses a service container).
/// The database is dropped and rebuilt once per test run.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Password = "Test-Password-123!";
    public const string FakeElevenLabsKey = "test-only-elevenlabs-key-0000";
    public const string ShiftKey = "test-only-echo-shift-key";
    public const string TelegramOwner = "111111";
    public const string TelegramSecret = "test-only-telegram-webhook-secret";

    /// <summary>Day 3: every HTTP call the news radar makes lands here instead of the internet.</summary>
    public FakeNewsWeb FakeWeb { get; } = new();

    /// <summary>Day 5: LinkedIn's OAuth, userinfo, Posts and comments.</summary>
    public FakeLinkedIn LinkedIn { get; } = new();
    public const string LinkedInClientId = "test-linkedin-client";

    /// <summary>Day 9: Google sign-in and the YouTube Data API.</summary>
    public FakeYouTube YouTube { get; } = new();
    public const string GoogleClientId = "test-google-client.apps.googleusercontent.com";

    /// <summary>Day 10: the Instagram Graph API.</summary>
    public FakeInstagram Instagram { get; } = new();

    /// <summary>Day 6: ElevenLabs voice and lip sync, R2 and ffmpeg.</summary>
    public FakeElevenLabs Eleven { get; } = new();
    public FakeStorage Storage { get; } = new();
    public FakeVideoTools Video { get; } = new();

    /// <summary>Stand-ins for the recorded base clips (only their names matter; the fake ffmpeg reads nothing).</summary>
    public string BaseClips { get; } = MakeBaseClips();

    private static string MakeBaseClips()
    {
        var dir = Path.Combine(Path.GetTempPath(), "signaldesk-test-clips", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var name in new[] { "base-01.mp4", "base-02.mp4", "base-03.mp4" }) File.WriteAllText(Path.Combine(dir, name), "clip");
        return dir;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = Environment.GetEnvironmentVariable("TEST_DB")
                ?? throw new InvalidOperationException("Set TEST_DB to a Postgres connection string for signaldesk_test."),
            ["Jwt:SigningKey"] = "test-only-signing-key-at-least-32-bytes-long!",
            ["Database:MigrateOnStartup"] = "false",
            ["Seed:DemoData"] = "false",
            ["Seed:OwnerPassword"] = Password,
            ["Seed:EditorPassword"] = Password,
            ["Seed:ViewerPassword"] = Password,
            ["Seed:DemoPassword"] = Password,
            ["RateLimits:LoginPerMinute"] = "100000",
            ["RateLimits:RequestsPerMinute"] = "100000",
            ["Smtp:Host"] = "127.0.0.1",
            ["Smtp:Port"] = "1",              // nothing listens here: the test email must fail cleanly
            ["ElevenLabs:ApiKey"] = FakeElevenLabsKey, // only to prove the status endpoint never echoes a key
            ["Telegram:BotToken"] = "",          // no token: nothing is sent and polling stays off
            ["Telegram:OwnerChatId"] = TelegramOwner,
            ["Telegram:WebhookSecret"] = TelegramSecret,
            ["Ai:Gemini:ApiKey"] = "",           // grounded search is skipped in tests
            ["Radar:ShiftKey"] = ShiftKey,
            // Day 5: packs are built on request in tests (no background writer racing the assertions).
            ["Content:AutoBuildOnPick"] = "false",
            ["LinkedIn:ClientId"] = LinkedInClientId,
            ["LinkedIn:ClientSecret"] = "test-linkedin-secret",
            ["LinkedIn:AuthBaseUrl"] = "https://linkedin.test",
            ["LinkedIn:ApiBaseUrl"] = "https://api.linkedin.test",
            // Day 6: renders run on request in tests (RenderService.ProcessNextAsync), not in the background.
            ["Media:WorkerEnabled"] = "false",
            ["Media:BaseClipsPath"] = BaseClips,
            ["ElevenLabs:BaseUrl"] = "https://api.elevenlabs.test",
            // Day 9: YouTube against the fake Google.
            ["YouTube:ClientId"] = GoogleClientId,
            ["YouTube:ClientSecret"] = "test-google-secret",
            ["YouTube:AuthBaseUrl"] = "https://accounts.google.test",
            ["YouTube:TokenUrl"] = "https://oauth2.google.test/token",
            ["YouTube:RevokeUrl"] = "https://oauth2.google.test/revoke",
            ["YouTube:ApiBaseUrl"] = "https://youtube.google.test",
            // Day 10: Instagram against the fake Graph API; no waiting between status reads; the scheduler runs on request.
            ["Instagram:AccessToken"] = FakeInstagram.Token,
            ["Instagram:UserId"] = FakeInstagram.UserId,
            ["Instagram:GraphBaseUrl"] = "https://graph.facebook.test",
            ["Instagram:GraphVersion"] = "v25.0",
            ["Instagram:PollSeconds"] = "0",
            ["Scheduler:Enabled"] = "false",
            // Day 12: no waiting between tries, and one test's failures never cut a service off for the next.
            ["Providers:RetryBaseMs"] = "0",
            ["Providers:BreakerFailures"] = "0",
            ["Providers:WatchEnabled"] = "false",
        }));
        builder.ConfigureTestServices(services =>
        {
            foreach (var name in new[] { RadarOptions.HttpClient, RadarOptions.NoRedirectClient, RadarOptions.GeminiClient })
                services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => new PassThrough(FakeWeb));
            services.AddHttpClient(LinkedInClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new PassThroughLinkedIn(LinkedIn));
            services.AddHttpClient(ElevenLabsClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Keep(Eleven));
            services.AddHttpClient(YouTubeClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Keep(YouTube));
            services.AddHttpClient(InstagramClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Keep(Instagram));
            services.AddSingleton<IMediaStorage>(Storage);
            services.AddSingleton<IVideoTools>(Video);
            services.AddSingleton(new RenderTiming { PollDelayFactor = 0, RetryDelay = TimeSpan.Zero });
        });
    }

    /// <summary>A new handler each time (the client factory disposes them) that forwards to the one shared fake web.</summary>
    private sealed class PassThrough(FakeNewsWeb web) : DelegatingHandler(web)
    {
        protected override void Dispose(bool disposing) { /* keep the shared fake web alive */ }
    }

    private sealed class Keep(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { /* keep the shared fake alive */ }
    }

    private sealed class PassThroughLinkedIn(FakeLinkedIn linkedIn) : DelegatingHandler(linkedIn)
    {
        protected override void Dispose(bool disposing) { /* keep the shared fake alive */ }
    }

    public async Task InitializeAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>();
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<DemoSeeder>().RunAsync();
    }

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;

    public async Task<HttpClient> SignedInClientAsync(string email)
    {
        var client = CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<LoginBody>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.AccessToken);
        return client;
    }

    public sealed record LoginBody(string AccessToken, int ExpiresIn, UserBody User);
    public sealed record UserBody(Guid Id, string Email, string Name, bool IsDemo);
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}
