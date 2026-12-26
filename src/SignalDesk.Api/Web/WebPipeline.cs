using SignalDesk.Infrastructure.Providers;
using Serilog.Context;

namespace SignalDesk.Api;

public static class WebPipeline
{
    public const string CorrelationHeader = "X-Correlation-Id";

    /// <summary>Every request gets an id (the caller's, if it sent a safe one); it is logged and returned.</summary>
    public static IApplicationBuilder UseCorrelationId(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        var id = ctx.Request.Headers[CorrelationHeader].ToString();
        if (id.Length is 0 or > 64 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            id = Guid.NewGuid().ToString("N");
        ctx.TraceIdentifier = id;
        CallScope.RequestId = id;
        ctx.Response.OnStarting(() =>
        {
            ctx.Response.Headers[CorrelationHeader] = id;
            return Task.CompletedTask;
        });
        using (LogContext.PushProperty("CorrelationId", id))
            await next(ctx);
    });

    /// <summary>The API only serves JSON, so the strictest browser headers fit (GrowthDesk Day 15 ZAP fixes included).</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        ctx.Response.OnStarting(() =>
        {
            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
            h["Cross-Origin-Resource-Policy"] = "same-origin";
            h["Cross-Origin-Opener-Policy"] = "same-origin";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            h["Cache-Control"] = "no-store";
            return Task.CompletedTask;
        });
        await next(ctx);
    });

    public static IServiceCollection AddSignalDeskErrors(this IServiceCollection services)
    {
        // Unreadable JSON becomes a 400, not a 500.
        services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
        {
            ctx.ProblemDetails.Extensions.Remove("exception");   // never send stack traces
            ctx.ProblemDetails.Extensions["correlationId"] = ctx.HttpContext.TraceIdentifier;
        });
        return services;
    }
}
