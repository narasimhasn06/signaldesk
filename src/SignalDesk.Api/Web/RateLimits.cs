using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace SignalDesk.Api;

public sealed class RateLimitSettings
{
    public const string Section = "RateLimits";
    /// <summary>Sign-in attempts per minute per address.</summary>
    public int LoginPerMinute { get; set; } = 5;
    /// <summary>All other requests per minute per address.</summary>
    public int RequestsPerMinute { get; set; } = 120;
}

public static class RateLimits
{
    public const string LoginPolicy = "login";

    public static IServiceCollection AddSignalDeskRateLimits(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<RateLimitSettings>(config.GetSection(RateLimitSettings.Section));
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (ctx, ct) =>
            {
                ctx.HttpContext.Response.Headers.RetryAfter = "60";
                await Results.Problem("Too many attempts. Wait a minute and try again.",
                    statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(ctx.HttpContext);
            };
            // Limits are read per request, so a test (or a .env change after restart) can set them.
            o.AddPolicy(LoginPolicy, ctx => RateLimitPartition.GetFixedWindowLimiter(
                "login:" + ClientKey(ctx),
                _ => Window(Settings(ctx).LoginPerMinute)));
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetFixedWindowLimiter(
                "all:" + ClientKey(ctx),
                _ => Window(Settings(ctx).RequestsPerMinute)));
        });
        return services;
    }

    private static RateLimitSettings Settings(HttpContext ctx) =>
        ctx.RequestServices.GetRequiredService<IOptionsMonitor<RateLimitSettings>>().CurrentValue;

    private static FixedWindowRateLimiterOptions Window(int permits) => new()
    {
        PermitLimit = Math.Max(permits, 1),
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
    };

    /// <summary>Locally there are no proxies, so the connection address is the visitor. Day 10 adds the proxy headers.</summary>
    private static string ClientKey(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
