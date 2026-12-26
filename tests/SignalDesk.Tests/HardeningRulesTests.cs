using System.Net;
using Microsoft.Extensions.Options;
using SignalDesk.Core.Content;
using SignalDesk.Core.Domain;
using SignalDesk.Core.Metrics;
using SignalDesk.Core.Radar;
using SignalDesk.Infrastructure.Providers;

namespace SignalDesk.Tests;

/// <summary>Day 12 Part B: retries only where they are safe, the circuit breaker and its alerts, advice and site rules, LinkedIn's pasted page.</summary>
public class HardeningRulesTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; } = new(2026, 12, 26, 1, 0, 0, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private sealed class Service : HttpMessageHandler
    {
        public Queue<object> Answers { get; } = new();
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var a = Answers.Count > 0 ? Answers.Dequeue() : HttpStatusCode.OK;
            return a is Exception ex ? Task.FromException<HttpResponseMessage>(ex) : Task.FromResult(new HttpResponseMessage((HttpStatusCode)a));
        }
    }

    private static (HttpClient Client, Service Service, ProviderMonitor Monitor, Clock Clock) Setup(string provider)
    {
        var (clock, service) = (new Clock(), new Service());
        var o = Options.Create(new ProviderOptions { RetryBaseMs = 0, BreakerFailures = 3, BreakerSeconds = 120 });
        var monitor = new ProviderMonitor(o, clock);
        return (new HttpClient(new ProviderGuard(provider, monitor, o, clock) { InnerHandler = service }), service, monitor, clock);
    }

    [Fact]
    public async Task Reading_is_tried_again_and_noted_as_one_call()
    {
        var (client, service, monitor, _) = Setup(Providers.YouTube);
        service.Answers.Enqueue(HttpStatusCode.BadGateway);
        service.Answers.Enqueue(new HttpRequestException("reset"));
        CallScope.RequestId = "req-1";
        Assert.True((await client.GetAsync("https://youtube.test/v3/videos?access_token=secret")).IsSuccessStatusCode);
        var call = Assert.Single(monitor.TakeCalls());
        Assert.Equal((3, 200, null, "youtube.test/v3/videos", "req-1"), (call.Attempts, call.Status, call.Error, call.Target, call.RequestId));
    }

    [Theory]
    [InlineData(Providers.LinkedIn)]
    [InlineData(Providers.Instagram)]
    [InlineData(Providers.ElevenLabs)]
    [InlineData(Providers.Brevo)]
    [InlineData(Providers.Telegram)]
    public async Task A_post_is_never_sent_twice(string provider)
    {
        var (client, service, _, _) = Setup(provider);
        service.Answers.Enqueue(HttpStatusCode.InternalServerError);
        Assert.Equal(HttpStatusCode.InternalServerError, (await client.PostAsync("https://x.test/posts", new StringContent("hello"))).StatusCode);
        Assert.Equal(1, service.Calls);
    }

    [Fact]
    public async Task Gemini_and_a_busy_Telegram_are_asked_again()
    {
        var (gemini, g, _, _) = Setup(Providers.Gemini);
        g.Answers.Enqueue(HttpStatusCode.ServiceUnavailable);
        Assert.True((await gemini.PostAsync("https://g.test/generate", new StringContent("x"))).IsSuccessStatusCode);
        var (telegram, t, monitor, _) = Setup(Providers.Telegram);
        t.Answers.Enqueue(HttpStatusCode.TooManyRequests);
        Assert.True((await telegram.PostAsync("https://api.telegram.test/bot123:SECRET/sendMessage", new StringContent("x"))).IsSuccessStatusCode);
        Assert.Equal("sendMessage", Assert.Single(monitor.TakeCalls()).Target);   // the bot token is never stored
    }

    [Fact]
    public async Task A_dead_service_is_left_alone_and_told_once_then_reported_back()
    {
        var (client, service, monitor, clock) = Setup(Providers.LinkedIn);
        for (var i = 0; i < 3; i++) service.Answers.Enqueue(HttpStatusCode.ServiceUnavailable);
        for (var i = 0; i < 3; i++) await client.PostAsync("https://x.test/posts", null);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync("https://x.test/posts", null));
        Assert.Contains("Nothing was sent", ex.Message);
        Assert.Equal(3, service.Calls);
        Assert.Equal(AlertKind.Down, Assert.Single(monitor.TakeAlerts()).Kind);
        Assert.Equal("Down", monitor.Health().Single(h => h.Provider == Providers.LinkedIn).State);

        clock.Now = clock.Now.AddSeconds(121);                      // one test call, which fails: still down, no second alert
        service.Answers.Enqueue(HttpStatusCode.ServiceUnavailable);
        await client.PostAsync("https://x.test/posts", null);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://x.test/me"));
        Assert.Empty(monitor.TakeAlerts());

        clock.Now = clock.Now.AddMinutes(10);
        await client.GetAsync("https://x.test/me");
        var back = Assert.Single(monitor.TakeAlerts());
        Assert.Equal("✅ <b>LinkedIn is back</b> after about 12 minutes.", ProviderWatch.Text(back, clock.Now));
        Assert.Equal("Working", monitor.Health().Single(h => h.Provider == Providers.LinkedIn).State);
    }

    [Fact]
    public async Task A_refused_key_is_told_once_but_a_channels_refusal_is_left_to_its_own_check()
    {
        var (client, service, monitor, _) = Setup(Providers.ElevenLabs);
        for (var i = 0; i < 2; i++) { service.Answers.Enqueue(HttpStatusCode.Unauthorized); await client.GetAsync("https://x.test/a"); }
        Assert.Equal(AlertKind.Refused, Assert.Single(monitor.TakeAlerts()).Kind);
        var (ig, s, m, _) = Setup(Providers.Instagram);
        s.Answers.Enqueue(HttpStatusCode.Forbidden);
        await ig.GetAsync("https://x.test/insights");
        Assert.Empty(m.TakeAlerts());
    }

    [Theory]
    [InlineData("You should buy Nvidia stock now.", true)]
    [InlineData("Now is the time to invest in AI stocks.", true)]
    [InlineData("Stop taking your medication and ask the bot.", true)]
    [InlineData("No need to hire a lawyer, Claude can do it.", true)]
    [InlineData("Nvidia's stock rose 4% after the report.", false)]
    [InlineData("The model passed a medical exam, its maker says.", false)]
    [InlineData("I'd start with the cloud option and read the privacy policy.", false)]
    [InlineData("You should invest in tests before you ship an agent.", false)]
    [InlineData("Lawyers can check contracts with it.", false)]
    public void Advice_on_money_health_and_law_is_stopped(string text, bool stopped)
    {
        Assert.Equal(stopped, AdviceRules.Problems(text).Count > 0);
        Assert.Equal(stopped, ContentRules.BlockingIssues(text).Count > 0);
    }

    [Theory]
    [InlineData("https://www.Example.com/news?x=1", "example.com")]
    [InlineData("blog.example.co.uk", "blog.example.co.uk")]
    [InlineData("not a site", null)]
    [InlineData("localhost", null)]
    [InlineData("10.0.0.1", null)]
    public void Sites_are_cleaned(string raw, string? site) => Assert.Equal(site, SiteRules.Clean(raw));

    [Fact]
    public void A_blocked_site_covers_its_subdomains_and_nothing_else()
    {
        Assert.False(SiteRules.Allows("https://news.bad.com/a", [], ["bad.com"]));
        Assert.True(SiteRules.Allows("https://notbad.com/a", [], ["bad.com"]));
        Assert.True(SiteRules.Allows("https://openai.com/a", ["openai.com"], []));
        Assert.False(SiteRules.Allows("https://other.com/a", ["openai.com"], []));
    }

    /// <summary>Written after the owner's own screenshot of LinkedIn's page (25 Dec 2026).</summary>
    private const string Page = "Home\nPost impressions\n1,064\nPost analytics\nExport\nNarasimha Murthy S N posted this • 3d\nAnthropic just released Claude Sonnet 5.6 and Opus 5.6 with major capability upgrades.\n…\n"
        + "Discovery\n306\nImpressions\nIn-network (followers and connections)\n50%\nOut-of-network\n50%\n178\nMembers reached\nProfile activity\n5\nProfile viewers from this post\n1\nFollowers gained from this post\n"
        + "Engagement\n2\nSocial engagements\nReactions\n2\nComments\n0\nReposts\n0\nSaves\n0\nSends on LinkedIn\n0\nTop demographics\nSeniority\nSenior\n50%\n";

    [Fact]
    public void The_pasted_analytics_page_is_read()
    {
        Assert.Equal(new PastedNumbers(306, 2, 0, 0), LinkedInPaste.Read(Page));
        Assert.Equal(new PastedNumbers(306, 2, 0, 0), LinkedInPaste.Read(Page.Replace("306\nImpressions", "306 Impressions").Replace("Reactions\n2", "Reactions 2").Replace("Comments\n0", "Comments\t0").Replace("\n", "\r\n")));
        Assert.Equal(new PastedNumbers(12_500, 1_204, 31, null), LinkedInPaste.Read("Discovery\n12.5K\nImpressions\nEngagement\nReactions\n1,204\nComments\n31\nReposts\n"));
        Assert.Equal(new PastedNumbers(40, 3, null, 1), LinkedInPaste.Read("Impressions\n40\nEngagement\n3\nReactions\nComments\n1\nReposts\nSaves"));
        Assert.True(LinkedInPaste.Read("Anthropic just released Claude Sonnet 5.6. 5 points about comments and impressions.").Empty);
        Assert.True(LinkedInPaste.Read(null).Empty);
    }
}
