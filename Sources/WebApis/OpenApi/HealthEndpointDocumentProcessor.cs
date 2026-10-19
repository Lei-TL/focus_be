using NJsonSchema;
using NSwag;
using NSwag.Generation.Processors;
using NSwag.Generation.Processors.Contexts;

namespace WebApis.OpenApi;

// MapHealthChecks không sinh ApiDescription nên NSwag không thấy /health.
// Bổ sung khai báo tương đương Produces(200)/Produces(503) của mapping trong
// WebApplicationExtensions, để schema phục vụ, schema xuất và file commit giống nhau.
public sealed class HealthEndpointDocumentProcessor : IDocumentProcessor
{
    public void Process(DocumentProcessorContext context)
    {
        if (context.Document.Paths.ContainsKey("/health"))
            return;

        var operation = new OpenApiOperation { Summary = "Service health check" };
        operation.Responses["200"] = JsonResponse("Healthy");
        operation.Responses["503"] = JsonResponse("Unhealthy");

        var pathItem = new OpenApiPathItem();
        pathItem[OpenApiOperationMethod.Get] = operation;
        context.Document.Paths["/health"] = pathItem;
    }

    private static OpenApiResponse JsonResponse(string description)
    {
        var schema = new JsonSchema { Type = JsonObjectType.Object };
        schema.Properties["status"] = new JsonSchemaProperty { Type = JsonObjectType.String };
        schema.RequiredProperties.Add("status");

        var response = new OpenApiResponse { Description = description };
        response.Content["application/json"] = new OpenApiMediaType { Schema = schema };
        return response;
    }
}
