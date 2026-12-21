using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Infrastructure.Persistence;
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
            ["Telegram:BotToken"] = "",
        }));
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
