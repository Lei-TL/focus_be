using Domain.Enums;
using NJsonSchema;
using NSwag;
using NSwag.Generation.Processors;
using NSwag.Generation.Processors.Contexts;

namespace WebApis.OpenApi;

// Bổ sung phần NSwag không sinh: danh sách giá trị enum (lấy từ Domain/Enums, tự
// đồng bộ khi enum đổi), giới hạn validator của query/nội dung, default của
// page/pageSize, và description cho response còn rỗng (đặc biệt 409).
public sealed class ContractDocumentProcessor : IDocumentProcessor
{
    private static readonly IReadOnlyDictionary<string, string> ConflictDescriptions =
        new Dictionary<string, string>
        {
            ["/auth/register"] = "Email already registered",
            ["/sessions/start"] = "Work item is not open or an active session already exists",
            ["/sessions/{id}/events"] = "Session is already closed",
            ["/sessions/{id}/notes"] = "Notes or work item context changed, or this session cannot accept a handoff",
            ["/work-items/{id}/dependencies"] = "Dependency already exists",
            ["/work-items/{id}"] = "Work item has sessions and cannot be deleted",
        };

    public void Process(DocumentProcessorContext context)
    {
        var document = context.Document;
        foreach (var (schemaName, schema) in document.Components.Schemas)
            ApplySchemaMetadata(schemaName, schema);
        foreach (var (path, pathItem) in document.Paths)
            ApplyOperationMetadata(path, pathItem);
    }

    private static void ApplySchemaMetadata(string schemaName, JsonSchema schema)
    {
        foreach (var (propertyName, propertySchema) in schema.Properties)
        {
            if (OpenApiContract.EnumFields.TryGetValue((schemaName, propertyName), out var enumType))
                ApplyEnum(propertySchema, Enum.GetNames(enumType));
            else if ((schemaName == "EndSessionRequest" && propertyName == "reason")
                     || (schemaName == "SessionHistoryItem" && propertyName == "status"))
                ApplyEnum(propertySchema, OpenApiContract.EndReasonValues());
            else if ((schemaName is "SessionRead" or "EndedSessionDetail" && propertyName == "treeStatus")
                     || (schemaName is "TreeSession" or "TreeCluster" && propertyName == "status"))
                ApplyEnum(propertySchema, ["valid", "invalid", "cancelled", "unknown"]);
            else if (schemaName is "SessionRead" or "EndedSessionDetail" or "TreeSession" or "TreeCluster"
                     && propertyName == "placement")
                ApplyEnum(propertySchema, ["branch", "pending", "unknown"]);
            else if ((schemaName is "SessionRead" or "EndedSessionDetail" && propertyName == "scoringFlags")
                     || (schemaName == "TreeSession" && propertyName == "flags"))
                ApplyEnum(propertySchema.Item ?? throw new InvalidOperationException("Scoring flags must be an array."), Enum.GetNames<Domain.Enums.ScoringFlags>()
                    .Where(name => name != nameof(Domain.Enums.ScoringFlags.None)).ToArray());

            if (schemaName == "SaveSessionNotesRequest" && propertyName is "version" or "contextVersion")
                propertySchema.Minimum = 0;
            if (schemaName == "SessionHistoryPage" && propertyName == "unknownDateCount")
            {
                propertySchema.Minimum = 0;
                propertySchema.Description = "Closed sessions with no stored date, matching this account, work item and status before date filtering.";
            }
            if (schemaName == "WeeklyStats" && propertyName == "unknownDateCount")
            {
                propertySchema.Minimum = 0;
                propertySchema.Description = "Completed sessions without a scoring date for this account and its work items, including zero or unknown credits. Excludes known invalid sessions. These sessions cannot be assigned to a week.";
            }
            if (schemaName is "WeeklyStats" or "WeeklyDay" or "WeeklyTaskType" or "WeeklyProject"
                && propertyName == "creditedSeconds")
            {
                propertySchema.Minimum = 0;
                if (schemaName is "WeeklyStats" or "WeeklyDay")
                    propertySchema.Description = "Sum of known credits. Zero for an empty period, null when all candidate credits are unknown.";
            }
            if (schemaName == "WeeklyStats" && propertyName == "partial")
                propertySchema.Description = "Some credits, activity types, project names or scoring dates are unknown.";
            if (schemaName == "WeeklyDay" && propertyName == "partial")
                propertySchema.Description = "At least one credit on this date is unknown.";
            if (OpenApiContract.ArrayBounds.TryGetValue((schemaName, propertyName), out var bounds))
            {
                propertySchema.MinItems = bounds.Min;
                propertySchema.MaxItems = bounds.Max;
            }
            if (OpenApiContract.StringBounds.TryGetValue((schemaName, propertyName), out var length))
            {
                propertySchema.MinLength = length.Min;
                propertySchema.MaxLength = length.Max;
            }
        }
    }

    private static void ApplyOperationMetadata(string path, OpenApiPathItem pathItem)
    {
        foreach (var (method, operation) in pathItem)
        {
            foreach (var (status, response) in operation.Responses)
            {
                if (status == "409" && path == "/work-items/{id}" && method == OpenApiOperationMethod.Put)
                {
                    response.Description = "Development context was changed by another edit";
                    continue;
                }
                if (!string.IsNullOrEmpty(response.Description))
                    continue;
                response.Description = status == "409" && ConflictDescriptions.TryGetValue(path, out var conflict)
                    ? conflict
                    : DefaultDescription(status);
            }

            if (method == OpenApiOperationMethod.Get && path == "/work-items")
                ApplyListQueryParameters(operation);
            if (method == OpenApiOperationMethod.Get && path == "/sessions")
                ApplyHistoryQueryParameters(operation);
            if (method == OpenApiOperationMethod.Get && path == "/work-items/github/preview")
            {
                var url = operation.Parameters.Single(p => p.Kind == OpenApiParameterKind.Query && p.Name == "url");
                url.IsRequired = true;
                url.Schema.IsNullableRaw = false;
                url.Schema.MaxLength = 2048;
            }
            if (method == OpenApiOperationMethod.Get && path == "/stats/weekly")
            {
                var start = operation.Parameters.Single(p => p.Kind == OpenApiParameterKind.Query && p.Name == "weekStart");
                start.IsRequired = true;
                start.Schema.Format = "date";
                start.Schema.IsNullableRaw = false;
                start.Description = "Monday in YYYY-MM-DD format. Uses stored local scoring dates through Sunday inclusive.";
            }
        }
    }

    private static void ApplyHistoryQueryParameters(OpenApiOperation operation)
    {
        foreach (var parameter in operation.Parameters)
        {
            if (parameter.Kind != OpenApiParameterKind.Query || parameter.Schema is null)
                continue;
            parameter.IsRequired = false;
            switch (parameter.Name)
            {
                case "from":
                case "to":
                    parameter.Schema.Format = "date";
                    parameter.Description = "Inclusive bound on the stored local scoring date (YYYY-MM-DD). Undated sessions are excluded when either bound is set.";
                    break;
                case "status":
                    ApplyEnum(parameter.Schema, OpenApiContract.EndReasonValues());
                    break;
                case "cursor":
                    parameter.Description = "Use nextCursor with the same filters and page size.";
                    parameter.Schema.MaxLength = 1024;
                    break;
                case "pageSize":
                    parameter.Schema.Minimum = 1;
                    parameter.Schema.Maximum = 100;
                    parameter.Schema.Default = 20;
                    break;
            }
        }
    }

    private static void ApplyListQueryParameters(OpenApiOperation operation)
    {
        foreach (var parameter in operation.Parameters)
        {
            if (parameter.Kind != OpenApiParameterKind.Query || parameter.Schema is null)
                continue;
            switch (parameter.Name)
            {
                case "q":
                    parameter.Description = "Literal substring of the work item title or issue key, ignoring case";
                    parameter.Schema.MaxLength = 200;
                    break;
                case "projectName":
                    parameter.Description = "Exact project name, ignoring case";
                    parameter.Schema.MaxLength = 120;
                    break;
                case "status":
                    parameter.Description = "Filter by work item status (default: all)";
                    ApplyEnum(parameter.Schema, Enum.GetNames<WorkItemStatus>());
                    break;
                case "type":
                    parameter.Description = "Filter by task type (default: all)";
                    ApplyEnum(parameter.Schema, Enum.GetNames<TaskType>());
                    break;
                case "page":
                    parameter.IsRequired = false;
                    parameter.Description = "Page number (default 1, minimum 1)";
                    parameter.Schema.Minimum = 1;
                    parameter.Schema.Default = 1;
                    break;
                case "pageSize":
                    parameter.IsRequired = false;
                    parameter.Description = "Page size (default 20, minimum 1, maximum 100)";
                    parameter.Schema.Minimum = 1;
                    parameter.Schema.Maximum = 100;
                    parameter.Schema.Default = 20;
                    break;
            }
        }
    }

    private static void ApplyEnum(JsonSchema schema, IReadOnlyList<string> values)
    {
        schema.Type = JsonObjectType.String;
        schema.Enumeration.Clear();
        foreach (var value in values)
            schema.Enumeration.Add(value);
    }

    private static string DefaultDescription(string status) => status switch
    {
        "400" => "Bad Request",
        "401" => "Unauthorized",
        "403" => "Forbidden",
        "404" => "Not Found",
        "409" => "Conflict",
        "429" => "Too Many Requests",
        _ => status,
    };
}
