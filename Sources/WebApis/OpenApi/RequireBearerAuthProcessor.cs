using Microsoft.AspNetCore.Authorization;
using NSwag;
using NSwag.Generation.AspNetCore;
using NSwag.Generation.Processors;
using NSwag.Generation.Processors.Contexts;

namespace WebApis.OpenApi;

// Doc-only: phản ánh đúng auth runtime (endpoint tự trả 401 khi thiếu user).
// Endpoint nào AllowAnonymous thì operation không yêu cầu Bearer, còn lại yêu cầu.
public sealed class RequireBearerAuthProcessor : IOperationProcessor
{
    public const string SchemeName = "JWTBearerAuth";

    public bool Process(OperationProcessorContext context)
    {
        var description = context.OperationDescription;
        var operation = description?.Operation;
        if (operation is null)
            return true;
        var metadata = (context as AspNetCoreOperationProcessorContext)
            ?.ApiDescription.ActionDescriptor?.EndpointMetadata;
        // /health là minimal API duy nhất ngoài FastEndpoints; giữ anonymous tường minh
        // theo bảng contract (AllowAnonymous đã gắn nhưng ApiExplorer có mục metadata null).
        var anonymous = metadata?.OfType<IAllowAnonymous>().Any() is true
            || string.Equals(description!.Path, "/health", StringComparison.OrdinalIgnoreCase);
        operation.Security ??= new List<OpenApiSecurityRequirement>();
        operation.Security.Clear();
        if (!anonymous)
            operation.Security.Add(new OpenApiSecurityRequirement { [SchemeName] = Array.Empty<string>() });
        return true;
    }
}
