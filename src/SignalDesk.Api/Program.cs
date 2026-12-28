using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Events;
using SignalDesk.Api;
using SignalDesk.Api.Auth;
using SignalDesk.Api.Content;
using SignalDesk.Api.Media;
using SignalDesk.Api.Endpoints;
using SignalDesk.Api.Telegram;
using SignalDesk.Infrastructure;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Seed;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilog(log => log
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Service", "api")
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}"));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSignalDeskInfrastructure(builder.Configuration);
builder.Services.AddSignalDeskAuth(builder.Configuration);
builder.Services.AddSignalDeskRateLimits(builder.Configuration);
builder.Services.AddSignalDeskErrors();
// Day 4: button taps from Telegram (local long polling; idle when TELEGRAM_UPDATES_MODE is webhook or the token is empty).
builder.Services.AddHostedService<TelegramPollingService>();
// Day 5: the writer runs in the background after a Pick.
builder.Services.AddHostedService<ContentWorker>();
builder.Services.AddSingleton<StuckPacks>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<StuckPacks>());
// Day 6: avatar renders (voice, lip sync, R2) run in the background too.
builder.Services.AddHostedService<MediaWorker>();
// Day 10: scheduled posts (LinkedIn, YouTube, Instagram) and Instagram's Publish now.
builder.Services.Configure<SignalDesk.Api.Content.SchedulerOptions>(builder.Configuration.GetSection(SignalDesk.Api.Content.SchedulerOptions.Section));
builder.Services.AddHostedService<SchedulerWorker>();
// Day 10 (deployed): the 06:30 shift without n8n, and the base clips and music fetched from R2.
builder.Services.AddSingleton<MorningRun>();
builder.Services.AddHostedService<ShiftTimer>();
// Day 11 (deployed): the daily stand-up and the weekly report.
builder.Services.AddHostedService<EchoTimer>();
builder.Services.AddHostedService<MediaAssetsPuller>();
// Day 12: the call log, service alerts and LinkedIn reminders.
builder.Services.AddHostedService<ProviderWorker>();
// Day 10: behind Render's proxy (and Vercel's rewrite) the client's address comes in X-Forwarded-For; rate limits need it.
if (builder.Configuration.GetValue<bool>("Web:TrustProxy"))
    builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
        o.ForwardLimit = 2;
    });

var app = builder.Build();

if (app.Configuration.GetValue<bool>("Web:TrustProxy")) app.UseForwardedHeaders();
app.UseCorrelationId();
app.UseSecurityHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseSerilogRequestLogging();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Liveness: the process is up. Readiness: the database answers too.
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapGet("/health/ready", async (SignalDeskDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct)
        ? Results.Ok(new { status = "ready" })
        : Results.Problem("Database is not reachable.", statusCode: StatusCodes.Status503ServiceUnavailable)).AllowAnonymous();

app.MapAuthEndpoints();
app.MapWorkspaceEndpoints();
app.MapIntegrationEndpoints();
app.MapRadarEndpoints();
app.MapTopicEndpoints();
app.MapContentEndpoints();
app.MapMediaEndpoints();
app.MapEchoEndpoints();
app.MapMetricsEndpoints();
app.MapUploadEndpoints();

// Locally (Docker) the API applies migrations and seeds the demo data on start. Tests do this themselves.
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<SignalDeskDbContext>().Database.MigrateAsync();
    if (app.Configuration.GetValue<bool>("Seed:DemoData"))
        await scope.ServiceProvider.GetRequiredService<DemoSeeder>().RunAsync();
}

app.Run();

public partial class Program;
