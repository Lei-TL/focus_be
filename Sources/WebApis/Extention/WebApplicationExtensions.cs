using FastEndpoints;
using FastEndpoints.Swagger;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using WebApis.OpenApi;

namespace WebApis.Extention;

public static class WebApplicationExtensions
{
    // Một định nghĩa mapping duy nhất cho cả chạy app, xuất OpenAPI và tests,
    // để schema xuất ra đúng bằng schema đang phục vụ.
    public static WebApplication MapProjectEndpoints(this WebApplication app)
    {
        app.UseRouting();
        // CORS ngay sau routing và trước auth/rate limiter: preflight OPTIONS được
        // middleware CORS xử lý và short-circuit nên không bị 401/429. Điều kiện
        // duy nhất là host có gọi AddProjectCors (nơi đọc `Cors:AllowedOrigins`);
        // danh sách rỗng = policy không cho origin nào, và origin chốt lúc khởi
        // động nên đổi cấu hình phải restart.
        if (app.Services.GetService<ICorsPolicyProvider>() is not null)
            app.UseCors();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.UseFastEndpoints(options =>
        {
            options.Errors.ResponseBuilder = (failures, _, status) => new HttpValidationProblemDetails(
                failures.GroupBy(x => x.PropertyName).ToDictionary(g => g.Key, g => g.Select(x => x.ErrorMessage).ToArray()))
                { Status = status };
        });
        app.MapHealthChecks("/health", new HealthCheckOptions {
            ResponseWriter = (context, report) => context.Response.WriteAsJsonAsync(
                new { status = report.Status == HealthStatus.Healthy ? "healthy" : "unhealthy" })
        }).AllowAnonymous().WithSummary("Service health check")
            .WithMetadata(new ProducesResponseTypeMetadata(200), new ProducesResponseTypeMetadata(503));
        if (!app.Environment.IsProduction())
            app.UseSwaggerGen();
        return app;
    }
}
