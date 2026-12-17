using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Tests;

[Collection(ApiCollection.Name)]
public class AuthTests(ApiFactory factory)
{
    [Fact]
    public async Task Health_is_open_and_ready_checks_the_database()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task Owner_can_sign_in()
    {
        var res = await factory.CreateClient().PostAsJsonAsync("/api/auth/login",
            new { email = "OWNER@signaldesk.test ", password = ApiFactory.Password });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<ApiFactory.LoginBody>();
        Assert.False(string.IsNullOrEmpty(body!.AccessToken));
        Assert.Equal(DemoSeeder.OwnerEmail, body.User.Email);
        Assert.Equal(8 * 3600, body.ExpiresIn);
    }

    [Theory]
    [InlineData("owner@signaldesk.test", "wrong-password")]
    [InlineData("nobody@signaldesk.test", ApiFactory.Password)]
    [InlineData("", "")]
    public async Task Wrong_sign_in_gets_the_same_401(string email, string password)
    {
        var res = await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Contains("Invalid email or password", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Api_needs_a_token()
    {
        var res = await factory.CreateClient().GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task A_forged_token_is_refused()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJ4In0.bad");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Too_many_sign_in_attempts_get_429()
    {
        using var limited = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["RateLimits:LoginPerMinute"] = "3" })));
        var client = limited.CreateClient();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
            codes.Add((await client.PostAsJsonAsync("/api/auth/login", new { email = "x@y.z", password = "nope" })).StatusCode);

        Assert.Equal(new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized,
            HttpStatusCode.TooManyRequests }, codes);
    }
}
