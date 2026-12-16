using System.Text;
using System.Threading.RateLimiting;
using FastEndpoints;
using Infrastructure.Persistence;
using Infrastructure.UserModule.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

using FastEndpoints.Swagger;
using WebApis.OpenApi;

namespace WebApis.Extention;

public static class ServiceExtensions
{
    public static IServiceCollection AddProjectServices(this IServiceCollection services)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((options, configured) =>
            {
                var settings = configured.Value;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters {
                    ValidateIssuer = true, ValidIssuer = settings.Issuer,
                    ValidateAudience = true, ValidAudience = settings.Audience,
                    ValidateLifetime = true, ClockSkew = TimeSpan.Zero,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.Key)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256], NameClaimType = "sub", RoleClaimType = "role"
                };
            });
        services.AddAuthorization();
        services.AddHttpContextAccessor();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        services.AddFastEndpoints(options => options.Assemblies = [typeof(Program).Assembly]);
        services.AddSingleton<IStartupFilter, ReleaseHealthHeader>();
        services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");
        return services;
    }

    // CORS chỉ cần cho Expo web (app native không bị chặn). Policy luôn được
    // đăng ký, kể cả khi không có origin nào: danh sách rỗng thì middleware
    // không gắn header CORS, nên mặc định Production vẫn đóng cross-origin.
    // Đây là nơi duy nhất đọc `Cors:AllowedOrigins`; giá trị được chốt lúc khởi
    // động nên đổi origin phải restart app.
    public static IServiceCollection AddProjectCors(this IServiceCollection services, IConfiguration configuration)
    {
        var origins = CorsConfiguration.ReadAllowedOrigins(configuration);
        services.AddCors(options => options.AddDefaultPolicy(policy => policy
            .WithOrigins(origins)
            .WithHeaders("Authorization", "Content-Type")
            .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")));
        return services;
    }

    public static IServiceCollection AddProjectOpenApi(this IServiceCollection services)
    {
        services.SwaggerDocument(options =>
        {
            options.ShortSchemaNames = true;
            options.EnableJWTBearerAuth = true;
            options.DocumentSettings = settings =>
            {
                settings.Title = ApiInfo.Title;
                settings.Version = ApiInfo.Version;
                settings.Description = "Focus API — OpenAPI contracts for FE codegen.";
                settings.DocumentProcessors.Add(new HealthEndpointDocumentProcessor());
                settings.DocumentProcessors.Add(new ContractDocumentProcessor());
                settings.OperationProcessors.Add(new RequireBearerAuthProcessor());
                settings.SchemaSettings.SchemaProcessors.Add(new ContractSchemaProcessor());
            };
        });
        return services;
    }
}
