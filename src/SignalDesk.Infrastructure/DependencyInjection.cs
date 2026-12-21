using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SignalDesk.Core.Domain;
using SignalDesk.Infrastructure.Activity;
using SignalDesk.Infrastructure.Email;
using SignalDesk.Infrastructure.Integrations;
using SignalDesk.Infrastructure.Persistence;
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
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSignalDeskIntegrations(config);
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
