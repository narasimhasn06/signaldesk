using System.Net;

namespace SignalDesk.Tests;

[Collection(ApiCollection.Name)]
public class WebTests(ApiFactory factory)
{
    [Fact]
    public async Task Security_headers_are_on_every_answer()
    {
        var res = await factory.CreateClient().GetAsync("/health");
        foreach (var header in new[] { "X-Content-Type-Options", "X-Frame-Options", "Referrer-Policy",
                     "Content-Security-Policy", "Cross-Origin-Resource-Policy", "Cross-Origin-Opener-Policy", "Cache-Control" })
            Assert.True(res.Headers.Contains(header) || res.Content.Headers.Contains(header), $"missing {header}");
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task A_safe_correlation_id_is_echoed_and_an_unsafe_one_replaced()
    {
        var client = factory.CreateClient();
        var good = new HttpRequestMessage(HttpMethod.Get, "/health");
        good.Headers.Add("X-Correlation-Id", "abc-123");
        Assert.Equal("abc-123", (await client.SendAsync(good)).Headers.GetValues("X-Correlation-Id").Single());

        var bad = new HttpRequestMessage(HttpMethod.Get, "/health");
        bad.Headers.Add("X-Correlation-Id", "<script>");
        Assert.NotEqual("<script>", (await client.SendAsync(bad)).Headers.GetValues("X-Correlation-Id").Single());
    }

    [Fact]
    public async Task Errors_are_problem_details_without_stack_traces()
    {
        var res = await factory.CreateClient().GetAsync("/api/no-such-route");
        Assert.Contains(res.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.NotFound });
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        var body = await (await factory.CreateClient().PostAsync("/api/auth/login",
            new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"))).Content.ReadAsStringAsync();
        Assert.DoesNotContain("   at ", body);
    }
}
