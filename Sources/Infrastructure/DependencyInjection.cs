using System.Text;
using Application.UserModule.Abstractions;
using Application.WorkItemModule.Abstractions;
using Application.SessionModule.Abstractions;
using Domain.Entities.UserModule;
using Infrastructure.Interceptors;
using Infrastructure.Persistence;
using Infrastructure.UserModule.Persistence;
using Infrastructure.UserModule.Security;
using Infrastructure.WorkItemModule.Persistence;
using Infrastructure.SessionModule.Persistence;
using Infrastructure.SessionModule.BackgroundServices;
using Infrastructure.ScoringModule;
using Application.ScoringModule.Abstractions;
using Application.ScoringModule.Services;
using Application.MonthlyTreeModule.Abstractions;
using Infrastructure.MonthlyTreeModule;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
namespace Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddDatabaseService(this IServiceCollection services, IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("FocusDb");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Configure ConnectionStrings:FocusDb via user secrets or environment.");
        services.AddScoped<TrackingInterceptor>();
        services.AddDbContext<FocusDbContext>((provider, options) =>
            options.UseNpgsql(connection).AddInterceptors(provider.GetRequiredService<TrackingInterceptor>()));
        return services;
    }

    public static IServiceCollection AddUserInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JwtOptions>().Bind(configuration.GetSection("Jwt"))
            .Validate(x => !string.IsNullOrWhiteSpace(x.Key) && Encoding.UTF8.GetByteCount(x.Key) >= 32,
                "Jwt:Key must contain at least 32 bytes.")
            .Validate(x => !string.IsNullOrWhiteSpace(x.Issuer) && !string.IsNullOrWhiteSpace(x.Audience)
                && x.AccessMinutes > 0 && x.RefreshDays > 0, "Invalid JWT settings.")
            .ValidateOnStart();
        services.AddScoped<IUserAuthStore, UserAuthStore>();
        services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddScoped<IPasswordService, IdentityPasswordService>();
        services.AddScoped<ITokenIssuer, JwtTokenIssuer>();
        services.AddSingleton<ISeedGenerator, CryptoSeedGenerator>();
        services.AddSingleton(TimeProvider.System);
        return services;
    }

    public static IServiceCollection AddWorkItemInfrastructure(this IServiceCollection services)
    {
        services.AddScoped<IWorkItemStore, WorkItemStore>();
        services.AddScoped<ILinkedWorkItemStore, LinkedWorkItemStore>();
        services.AddSingleton<IGitHubIssueReader, WorkItemModule.GitHubIssueReader>();
        services.AddHttpClient(WorkItemModule.GitHubIssueReader.ClientName, client =>
        {
            client.BaseAddress = new Uri("https://api.github.com/");
            client.Timeout = TimeSpan.FromSeconds(6);
            client.MaxResponseContentBufferSize = 512 * 1024;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Focus-Issue-Import/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        return services;
    }

    public static IServiceCollection AddSessionInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ISessionStore, SessionStore>();
        services.AddScoped<IMonthlyTreeReader, MonthlyTreeReader>();
        services.AddSingleton<SessionTimeoutCursor>();
        services.AddScoped<IScoringService, ScoringService>();
        services.AddSingleton<IScoringConfigProvider, ScoringConfigProvider>();
        var timeout = new SessionTimeoutWorkerOptions();
        configuration.GetSection("SessionTimeout").Bind(timeout);
        services.AddSingleton(timeout);
        if (timeout.Enabled)
            services.AddHostedService<SessionTimeoutWorker>();
        return services;
    }
}
