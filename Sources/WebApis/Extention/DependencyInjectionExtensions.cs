using Application.Authentication;
using Application.SessionModule.Abstractions;
using Application.UserModule.Services;
using Application.WorkItemModule.Services;
using Application.SessionModule.Services;
using Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WebApis.Authentication;

namespace WebApis.Extention;

public static class DependencyInjectionExtensions
{
    public static IServiceCollection AddProjectDependencies(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDatabaseService(configuration);
        services.AddUserInfrastructure(configuration);
        services.AddWorkItemInfrastructure();
        services.AddSessionInfrastructure(configuration);
        services.AddScoped<AuthApplicationService>();
        services.AddScoped<WorkItemApplicationService>();
        services.AddScoped<SessionApplicationService>();
        services.AddScoped<ISessionTimeoutScanner, SessionTimeoutService>();
        services.AddScoped<ICurrentUser, CurrentUser>();
        return services;
    }
}
