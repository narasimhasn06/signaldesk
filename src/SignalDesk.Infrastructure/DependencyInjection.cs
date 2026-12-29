using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Channels;
using SignalDesk.Infrastructure.Content;
using SignalDesk.Infrastructure.Media;
using SignalDesk.Infrastructure.Metrics;
using SignalDesk.Infrastructure.Providers;
using SignalDesk.Infrastructure.Echo;
using SignalDesk.Infrastructure.Email;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Persistence;
using SignalDesk.Infrastructure.Radar;
using SignalDesk.Infrastructure.Research;
using SignalDesk.Infrastructure.Ai;
using SignalDesk.Infrastructure.Telegram;
using SignalDesk.Infrastructure.Topics;
using SignalDesk.Infrastructure.Seed;

namespace SignalDesk.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddSignalDeskInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        // The connection string is read when the first DbContext is made, so tests can supply their own.
        services.AddDbContext<SignalDeskDbContext>((sp, o) =>
        {
            var cs = sp.GetRequiredService<IConfiguration>().GetConnectionString("Default");
            if (string.IsNullOrWhiteSpace(cs))
                throw new InvalidOperationException("ConnectionStrings:Default is not set (ConnectionStrings__Default).");
            o.UseNpgsql(cs);
        });

        services.TryAddSingletonTimeProvider();
        services.AddScoped<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
        services.AddScoped<IActivityLogger, ActivityLogger>();
        services.AddScoped<DemoSeeder>();
        services.Configure<SeedOptions>(config.GetSection(SeedOptions.Section));
        services.Configure<SmtpOptions>(config.GetSection(SmtpOptions.Section));
        // Day 11: Brevo when its key is set, else plain SMTP (Mailpit on the laptop).
        services.Configure<BrevoOptions>(config.GetSection(BrevoOptions.Section));
        services.AddHttpClient(BrevoEmailSender.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30)).Guard(Providers.Providers.Brevo);
        services.AddSingleton<SmtpEmailSender>();
        services.AddSingleton<BrevoEmailSender>();
        services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<BrevoOptions>>().Value.ApiKey.Length > 0
            ? sp.GetRequiredService<BrevoEmailSender>() : sp.GetRequiredService<SmtpEmailSender>());
        services.AddSingleton<WorkLog>();
        services.AddScoped<EchoDesk>();
        services.AddScoped<EchoReporter>();
        // Day 12: metrics and learning.
        services.AddScoped<MetricsReader>();
        services.AddScoped<MetricsDesk>();
        services.AddScoped<WeightCoach>();
        services.AddScoped<LinkedInReminder>();
        // Day 12: retries, circuit breaker and call log around every outside service.
        services.Configure<ProviderOptions>(config.GetSection(ProviderOptions.Section));
        services.AddSingleton<ProviderMonitor>();
        services.AddScoped<ProviderWatch>();
        services.AddScoped<AutoPoster>();
        services.AddSignalDeskIntegrations(config);
        services.AddSignalDeskRadar(config);
        services.AddSignalDeskTopics(config);
        services.AddSignalDeskContent(config);
        services.AddSignalDeskMedia(config);
        return services;
    }

    private static IHttpClientBuilder Guard(this IHttpClientBuilder client, string provider) => client.AddHttpMessageHandler(sp => new ProviderGuard(provider,
        sp.GetRequiredService<ProviderMonitor>(), sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ProviderOptions>>(), sp.GetRequiredService<TimeProvider>()));

    /// <summary>Day 6: the avatar studio (ElevenLabs voice and lip sync, ffmpeg, R2).</summary>
    public static IServiceCollection AddSignalDeskMedia(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<MediaOptions>(config.GetSection(MediaOptions.Section));
        // Day 10: base clips and music for the deployed server, through R2.
        services.Configure<MediaAssetsOptions>(config.GetSection(MediaAssetsOptions.Section));
        services.AddScoped<MediaAssets>();
        services.AddHttpClient(ElevenLabsClient.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(5)).Guard(Providers.Providers.ElevenLabs);
        services.AddHttpClient(R2Storage.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(5)).Guard(Providers.Providers.R2);
        services.AddSingleton<RenderTiming>();
        services.AddScoped<ElevenLabsClient>();
        services.AddScoped<IMediaStorage, R2Storage>();
        services.AddSingleton<IVideoTools, FfmpegVideoTools>();
        services.AddScoped<RenderService>();
        services.AddScoped<ScriptTranslator>();
        services.AddScoped<ComposeService>();
        services.AddScoped<ThumbnailService>();
        return services;
    }

    /// <summary>Day 5: writer, fact-check, content packs, LinkedIn and encrypted channel tokens.</summary>
    public static IServiceCollection AddSignalDeskContent(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<ContentOptions>(config.GetSection(ContentOptions.Section));
        // Channel tokens are encrypted with Data Protection; the key ring lives in Postgres so it survives container rebuilds.
        services.AddDataProtection().SetApplicationName("SignalDesk");
        services.AddSingleton<Microsoft.Extensions.Options.IConfigureOptions<KeyManagementOptions>>(sp =>
            new Microsoft.Extensions.Options.ConfigureOptions<KeyManagementOptions>(o => o.XmlRepository = new DbXmlRepository(sp.GetRequiredService<IServiceScopeFactory>())));
        services.AddHttpClient(LinkedInClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30)).Guard(Providers.Providers.LinkedIn);
        services.AddSingleton<ContentQueue>();
        services.AddSingleton<TokenProtector>();
        services.AddScoped<FinalEditor>();
        services.AddScoped<LinkedInClient>();
        services.AddScoped<LinkedInConnector>();
        // Day 9: YouTube (Google sign-in, uploads up to a few minutes long).
        services.AddHttpClient(YouTubeClient.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(5)).Guard(Providers.Providers.YouTube);
        services.AddScoped<YouTubeClient>();
        services.AddScoped<YouTubeConnector>();
        services.AddScoped<YouTubePublisher>();
        // Day 10: Instagram Reels (Graph API, system-user token) and the per-channel scheduler.
        services.AddHttpClient(InstagramClient.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(2)).Guard(Providers.Providers.Instagram);
        services.AddScoped<InstagramClient>();
        services.AddScoped<InstagramConnector>();
        services.AddScoped<PinnedComment>();
        services.AddScoped<ReelSender>();
        services.AddScoped<ThumbnailFollowUp>();
        services.AddScoped<InstagramPublisher>();
        services.AddScoped<Workspaces.WorkspaceService>();
        // Day 13: the owner's own videos.
        services.AddScoped<Uploads.UploadService>();
        services.AddScoped<Uploads.UploadPublisher>();
        services.AddScoped<ChannelHealth>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<PhoneApproval>();
        services.AddScoped<ChannelPublishers>();
        services.AddSingleton<SchedulerSignal>();
        services.AddScoped<ContentWriter>();
        services.AddScoped<FactChecker>();
        services.AddScoped<ContentPackService>();
        return services;
    }

    /// <summary>Day 4: topics, scoring, cards and Telegram.</summary>
    public static IServiceCollection AddSignalDeskTopics(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<TopicsOptions>(config.GetSection(TopicsOptions.Section));
        services.AddHttpClient(TelegramClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60)).Guard(Providers.Providers.Telegram);
        services.AddScoped<GeminiClient>();
        services.AddScoped<TelegramClient>();
        // Reading the source pages in full, for the fact sheet and the trust score.
        services.AddHttpClient(PageReader.HttpClientName, c =>
        {
            c.Timeout = TimeSpan.FromSeconds(15);
            c.DefaultRequestHeaders.UserAgent.ParseAdd($"{PageReader.Agent}/1.0 (+https://github.com/narasimhasn06/signaldesk)");
            c.DefaultRequestHeaders.Accept.ParseAdd("text/html, text/plain;q=0.9, */*;q=0.1");
        }).ConfigurePrimaryHttpMessageHandler(PageReader.SafeHandler);
        services.AddHttpClient(PageReader.RobotsClientName, c =>
        {
            c.Timeout = TimeSpan.FromSeconds(6);
            c.DefaultRequestHeaders.UserAgent.ParseAdd($"{PageReader.Agent}/1.0 (+https://github.com/narasimhasn06/signaldesk)");
        }).ConfigurePrimaryHttpMessageHandler(PageReader.SafeHandler);
        services.AddSingleton<PageReader>();
        services.AddScoped<TopicResearcher>();
        services.AddScoped<TopicBuilder>();
        services.AddScoped<TopicDecisions>();
        services.AddScoped<MorningPipeline>();
        services.AddScoped<TelegramUpdateHandler>();
        return services;
    }

    /// <summary>Day 3: the news radar (collectors, shift runner and their HTTP clients).</summary>
    public static IServiceCollection AddSignalDeskRadar(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<RadarOptions>(config.GetSection(RadarOptions.Section));
        var userAgent = config[$"{RadarOptions.Section}:UserAgent"] ?? new RadarOptions().UserAgent;

        services.AddHttpClient(RadarOptions.HttpClient, c =>
        {
            c.Timeout = TimeSpan.FromSeconds(30);
            c.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            c.DefaultRequestHeaders.Accept.ParseAdd("application/rss+xml, application/atom+xml, application/xml;q=0.9, application/json;q=0.9, text/xml;q=0.8, */*;q=0.5");
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All });

        services.AddHttpClient(RadarOptions.NoRedirectClient, c =>
        {
            c.Timeout = TimeSpan.FromSeconds(15);
            c.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        services.AddHttpClient(RadarOptions.GeminiClient, c => c.Timeout = TimeSpan.FromSeconds(180)).Guard(Providers.Providers.Gemini);

        services.AddScoped<INewsCollector, RssCollector>();
        services.AddScoped<INewsCollector, HackerNewsCollector>();
        services.AddScoped<INewsCollector, GitHubTrendingCollector>();
        services.AddScoped<INewsCollector, GroundedSearchCollector>();
        services.AddScoped<ShiftRunner>();
        return services;
    }

    /// <summary>Day 2: settings for every outside service. Clients that use them arrive from Day 3 on.</summary>
    public static IServiceCollection AddSignalDeskIntegrations(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<AiOptions>(config.GetSection(AiOptions.Section));
        services.Configure<ElevenLabsOptions>(config.GetSection(ElevenLabsOptions.Section));
        services.Configure<TelegramOptions>(config.GetSection(TelegramOptions.Section));
        services.Configure<LinkedInOptions>(config.GetSection(LinkedInOptions.Section));
        services.Configure<YouTubeOptions>(config.GetSection(YouTubeOptions.Section));
        services.Configure<InstagramOptions>(config.GetSection(InstagramOptions.Section));
        services.Configure<R2Options>(config.GetSection(R2Options.Section));
        services.AddScoped<IntegrationStatusReader>();
        return services;
    }

    private static void TryAddSingletonTimeProvider(this IServiceCollection services)
    {
        if (services.All(d => d.ServiceType != typeof(TimeProvider)))
            services.AddSingleton(TimeProvider.System);
    }
}
