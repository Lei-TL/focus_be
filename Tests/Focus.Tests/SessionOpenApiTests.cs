using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Domain.Enums;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSwag.Generation;
using WebApis.Extention;
using WebApis.OpenApi;
using Xunit;

namespace Focus.Tests;

// Chặn việc để contracts/openapi.json lệch khỏi source. Sinh schema trong bộ nhớ
// bằng đúng pipeline đang phục vụ (ServiceExtensions + MapProjectEndpoints),
// không chạm DB (cấu hình giả, không request nào tới store).
public sealed class SessionOpenApiTests
{
    private const string ExportCommand =
        "dotnet run --project Sources/WebApis -- --export-openapi (chi tiet: contracts/README.md)";

    private static readonly (string Method, string Path)[] AnonymousOperations =
    [
        ("POST", "/auth/register"),
        ("POST", "/auth/login"),
        ("POST", "/auth/refresh"),
        ("GET", "/health"),
    ];

    [Fact]
    public async Task WorkItem_context_is_optional_on_write_but_always_returned_on_read()
    {
        await using var app = BuildApp("Development");
        using var document = JsonDocument.Parse(await GenerateNormalizedAsync(app));
        var root = document.RootElement;
        var schemas = root.GetProperty("components").GetProperty("schemas");
        var paths = root.GetProperty("paths");
        var queries = paths.GetProperty("/work-items").GetProperty("get").GetProperty("parameters")
            .EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!);
        foreach (var key in new[] { "q", "projectName" })
        {
            Assert.Contains(key, queries.Keys);
            Assert.False(queries[key].TryGetProperty("required", out var value) && value.GetBoolean());
        }
        Assert.Equal(120, queries["projectName"].GetProperty("schema").GetProperty("maxLength").GetInt32());
        Assert.True(paths.GetProperty("/work-items/{id}").GetProperty("put").GetProperty("responses")
            .TryGetProperty("409", out _));
        foreach (var name in new[] { "CreateWorkItemRequest", "UpdateWorkItemRequest" })
        {
            var schema = schemas.GetProperty(name);
            var required = schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()).ToArray();
            Assert.DoesNotContain("devContext", required);
            Assert.DoesNotContain("contextVersion", required);
            var context = schema.GetProperty("properties").GetProperty("devContext");
            if (context.TryGetProperty("oneOf", out var oneOf)) context = oneOf[0];
            var dto = schemas.GetProperty(context.GetProperty("$ref").GetString()!.Split('/').Last());
            Assert.False(dto.TryGetProperty("required", out var fields) && fields.GetArrayLength() > 0);
            var properties = dto.GetProperty("properties");
            foreach (var (field, max) in new[] { ("projectName", 120), ("issueKey", 64),
                         ("branchName", 255), ("filePath", 512), ("nextAction", 500) })
            {
                Assert.Equal(max, properties.GetProperty(field).GetProperty("maxLength").GetInt32());
                Assert.True(properties.GetProperty(field).GetProperty("nullable").GetBoolean());
            }
        }
    }

    [Fact]
    public async Task Scoring_evidence_is_explicit_even_when_it_is_unknown()
    {
        await using var app = BuildApp("Development");
        using var document = JsonDocument.Parse(await GenerateNormalizedAsync(app));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        foreach (var name in new[] { "SessionRead", "EndedSessionDetail", "TreeSession" })
        {
            var props = schemas.GetProperty(name).GetProperty("properties");
            var status = props.GetProperty(name == "TreeSession" ? "status" : "treeStatus");
            Assert.Equal(new[] { "valid", "invalid", "cancelled", "unknown" },
                status.GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal(new[] { "branch", "pending", "unknown" },
                props.GetProperty("placement").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal("date-time", props.GetProperty("serverStartTime").GetProperty("format").GetString());
            foreach (var field in new[] { "dailyCapApplied", "projectNameAtScoring", "workItemTitleAtScoring" })
                Assert.True(props.GetProperty(field).GetProperty("nullable").GetBoolean());
            if (name == "TreeSession") continue;
            var date = props.GetProperty("scoringLocalDate");
            Assert.Equal("date", date.GetProperty("format").GetString());
            Assert.True(date.GetProperty("nullable").GetBoolean());
        }
    }

    [Fact]
    public async Task Weekly_stats_require_a_Monday_and_keep_unknown_credits_and_labels_nullable()
    {
        await using var app = BuildApp("Development");
        using var document = JsonDocument.Parse(await GenerateNormalizedAsync(app));
        var root = document.RootElement;
        var get = root.GetProperty("paths").GetProperty("/stats/weekly").GetProperty("get");
        var start = Assert.Single(get.GetProperty("parameters").EnumerateArray());
        Assert.Equal("query", start.GetProperty("in").GetString());
        Assert.Equal("weekStart", start.GetProperty("name").GetString());
        Assert.True(start.GetProperty("required").GetBoolean());
        Assert.Equal("date", start.GetProperty("schema").GetProperty("format").GetString());
        Assert.Contains("Monday", start.GetProperty("description").GetString());
        var schemas = root.GetProperty("components").GetProperty("schemas");
        JsonElement Fields(string name) => schemas.GetProperty(name).GetProperty("properties");
        var stats = Fields("WeeklyStats");
        Assert.Equal("date", stats.GetProperty("weekStart").GetProperty("format").GetString());
        Assert.Equal("date", Fields("WeeklyDay").GetProperty("date").GetProperty("format").GetString());
        Assert.Equal(7, stats.GetProperty("days").GetProperty("minItems").GetInt32());
        Assert.Equal(7, stats.GetProperty("days").GetProperty("maxItems").GetInt32());
        Assert.Equal(0m, stats.GetProperty("unknownDateCount").GetProperty("minimum").GetDecimal());
        Assert.Contains("including zero", stats.GetProperty("unknownDateCount").GetProperty("description").GetString());
        foreach (var name in new[] { "WeeklyStats", "WeeklyDay", "WeeklyTaskType", "WeeklyProject" })
        {
            var credit = Fields(name).GetProperty("creditedSeconds");
            Assert.Equal("int64", credit.GetProperty("format").GetString());
            Assert.Equal(name is "WeeklyStats" or "WeeklyDay", credit.TryGetProperty("nullable", out var n) && n.GetBoolean());
        }
        var type = Fields("WeeklyTaskType").GetProperty("taskType");
        Assert.True(type.GetProperty("nullable").GetBoolean());
        Assert.Equal(Enum.GetNames<TaskType>(), type.GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.True(Fields("WeeklyProject").GetProperty("projectName").GetProperty("nullable").GetBoolean());
    }

    [Fact]
    public async Task History_only_lists_closed_sessions_and_binds_the_paging_contract()
    {
        await using var app = BuildApp("Development");
        using var document = JsonDocument.Parse(await GenerateNormalizedAsync(app));
        var root = document.RootElement;
        var parameters = root.GetProperty("paths").GetProperty("/sessions").GetProperty("get")
            .GetProperty("parameters").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!);
        Assert.Equal(6, parameters.Count);
        foreach (var p in parameters.Values)
        {
            Assert.Equal("query", p.GetProperty("in").GetString());
            Assert.False(p.TryGetProperty("required", out var required) && required.GetBoolean());
        }
        JsonElement Schema(string name) => parameters[name].GetProperty("schema");
        foreach (var field in new[] { "from", "to" })
            Assert.Equal("date", Schema(field).GetProperty("format").GetString());
        Assert.Equal("guid", Schema("workItemId").GetProperty("format").GetString());
        Assert.Equal(1024, Schema("cursor").GetProperty("maxLength").GetInt32());
        Assert.Equal(1d, Schema("pageSize").GetProperty("minimum").GetDouble());
        Assert.Equal(100d, Schema("pageSize").GetProperty("maximum").GetDouble());
        Assert.Equal(20, Schema("pageSize").GetProperty("default").GetInt32());
        var schemas = root.GetProperty("components").GetProperty("schemas");
        var fields = schemas.GetProperty("SessionHistoryItem").GetProperty("properties");
        foreach (var field in new[] { Schema("status"), fields.GetProperty("status") })
            Assert.Equal(new[] { "Completed", "Cancelled" }, field.GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.True(fields.GetProperty("scoringLocalDate").GetProperty("nullable").GetBoolean());
        Assert.Equal("#/components/schemas/SessionNotes", fields.GetProperty("notes").GetProperty("$ref").GetString());
        var page = schemas.GetProperty("SessionHistoryPage").GetProperty("properties");
        Assert.True(page.GetProperty("nextCursor").GetProperty("nullable").GetBoolean());
        Assert.Equal(0d, page.GetProperty("unknownDateCount").GetProperty("minimum").GetDouble());
    }

    [Fact]
    public async Task Notes_require_version_and_allow_selective_clear()
    {
        await using var app = BuildApp("Development");
        using var document = JsonDocument.Parse(await GenerateNormalizedAsync(app));
        var root = document.RootElement;
        var put = root.GetProperty("paths").GetProperty("/sessions/{id}/notes").GetProperty("put");
        Assert.True(put.GetProperty("responses").TryGetProperty("409", out _));
        var schemas = root.GetProperty("components").GetProperty("schemas");
        var request = schemas.GetProperty("SaveSessionNotesRequest");
        Assert.Equal(new[] { "version" }, request.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        var props = request.GetProperty("properties");
        Assert.Equal(5, props.EnumerateObject().Count());
        foreach (var field in new[] { "version", "contextVersion" })
            Assert.Equal(0m, props.GetProperty(field).GetProperty("minimum").GetDecimal());
        foreach (var field in new[] { "quickNote", "done", "nextAction" })
        {
            var text = props.GetProperty(field);
            Assert.True(text.GetProperty("nullable").GetBoolean());
            Assert.Equal(field == "nextAction" ? 500 : 2000, text.GetProperty("maxLength").GetInt32());
        }
        Assert.Contains("notes", schemas.GetProperty("SessionRead").GetProperty("required")
            .EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Scoring_response_schema_exposes_supported_statuses_and_flags()
    {
        await using var app = BuildApp("Development");
        using var document = JsonDocument.Parse(await GenerateNormalizedAsync(app));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        foreach (var name in new[] { "SessionRead", "EndedSessionDetail" })
        {
            var props = schemas.GetProperty(name).GetProperty("properties");
            var statuses = props.GetProperty("scoringStatus").GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToArray();
            Assert.Equal(new[] { "NotScored", "Scored" }, statuses);
            var flags = props.GetProperty("scoringFlags").GetProperty("items").GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToArray();
            Assert.Equal(new[] { "MissingHeartbeat", "IncompleteHeartbeat", "OutOfRangeEvent", "AmbiguousEventOrder", "SuspiciousTimestamp" }, flags);
        }
    }

    [Fact]
    public async Task Committed_schema_matches_in_memory_generation()
    {
        await using var app = BuildApp("Development");
        var generated = await GenerateNormalizedAsync(app);

        var path = Path.Combine(ArchitectureTests.FindRoot(), "contracts", "openapi.json");
        Assert.True(File.Exists(path), "contracts/openapi.json chua duoc xuat.");
        var committed = OpenApiExport.Normalize(await File.ReadAllTextAsync(path));

        Assert.True(generated.Equals(committed, StringComparison.Ordinal),
            "contracts/openapi.json da lech so voi source. Chay lai: " + ExportCommand);
    }

    [Fact]
    public async Task All_registered_routes_are_documented()
    {
        await using var app = BuildApp("Development");
        var generated = await GenerateNormalizedAsync(app);

        var routes = app.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText!)
            .Where(route => route.StartsWith("/", StringComparison.Ordinal))
            .Where(route => !route.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(routes);
        using var document = JsonDocument.Parse(generated);
        var paths = document.RootElement.GetProperty("paths");

        foreach (var route in routes)
            Assert.True(paths.TryGetProperty(route, out _),
                $"Route {route} da dang ky nhung khong co trong schema.");

        Assert.True(paths.TryGetProperty("/health", out _), "/health thieu trong schema.");
    }

    [Fact]
    public async Task Anonymous_endpoints_require_no_bearer_others_require_it()
    {
        await using var app = BuildApp("Development");
        var generated = await GenerateNormalizedAsync(app);

        using var document = JsonDocument.Parse(generated);
        var seen = new List<string>();
        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                var key = (operation.Name.ToUpperInvariant(), path.Name);
                seen.Add(key.Item1 + " " + key.Item2);
                var requiresBearer = operation.Value.TryGetProperty("security", out var security)
                    && security.ValueKind == JsonValueKind.Array
                    && security.EnumerateArray().Any(entry => entry.TryGetProperty("JWTBearerAuth", out _));

                if (AnonymousOperations.Contains(key))
                    Assert.False(requiresBearer, $"{key} la anonymous nhung doi Bearer.");
                else
                    Assert.True(requiresBearer, $"{key} can auth nhung thieu Bearer.");
            }
        }

        foreach (var (method, route) in AnonymousOperations)
            Assert.Contains(method + " " + route, seen);
    }

    [Fact]
    public async Task Document_info_and_naming_conventions()
    {
        await using var app = BuildApp("Development");
        var generated = await GenerateNormalizedAsync(app);

        using var document = JsonDocument.Parse(generated);
        var root = document.RootElement;

        Assert.Equal("Focus API", root.GetProperty("info").GetProperty("title").GetString());
        var version = root.GetProperty("info").GetProperty("version").GetString();
        Assert.Matches(@"^\d+\.\d+\.\d+$", version ?? string.Empty);

        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("JWTBearerAuth");
        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("Bearer", scheme.GetProperty("scheme").GetString());

        var schemas = root.GetProperty("components").GetProperty("schemas");
        // JSON camelCase, enum dang chuoi (DTO tra string, khong phai so).
        var session = schemas.GetProperty("SessionDetail").GetProperty("properties");
        Assert.True(session.TryGetProperty("sessionId", out _), "SessionDetail phai camelCase.");
        Assert.True(session.TryGetProperty("serverStartTime", out _), "SessionDetail phai camelCase.");
        var workItem = schemas.GetProperty("WorkItemDetail").GetProperty("properties");
        Assert.Equal("string", workItem.GetProperty("type").GetProperty("type").GetString());
        Assert.Equal("string", workItem.GetProperty("status").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Production_serves_no_swagger_routes()
    {
        await using var app = BuildApp("Production");
        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
            Assert.Equal(HttpStatusCode.NotFound,
                (await client.GetAsync("/swagger/v1/swagger.json")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await client.GetAsync("/swagger/index.html")).StatusCode);

            // API van phuc vu: login body rong rot validation 400, khong cham DB.
            var login = await client.PostAsJsonAsync("/auth/login", new { });
            Assert.Equal(HttpStatusCode.BadRequest, login.StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Response_schemas_require_every_property()
    {
        await using var app = BuildApp("Development");
        var generated = await GenerateNormalizedAsync(app);

        using var document = JsonDocument.Parse(generated);
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        foreach (var type in OpenApiContract.ResponseDtoTypes)
        {
            var name = OpenApiContract.SchemaNameFor(type);
            Assert.True(schemas.TryGetProperty(name, out var schema), $"Thieu schema {name}.");
            var required = schema.GetProperty("required").EnumerateArray()
                .Select(x => x.GetString()!).ToHashSet();
            var properties = schema.GetProperty("properties");

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var jsonName = OpenApiContract.JsonName(property.Name);
                Assert.True(properties.TryGetProperty(jsonName, out _), $"{name}.{jsonName} thieu trong schema.");
                Assert.Contains(jsonName, required);
            }
        }
    }

    [Fact]
    public async Task Enum_fields_match_domain_enum_names()
    {
        await using var app = BuildApp("Development");
        var generated = await GenerateNormalizedAsync(app);

        using var document = JsonDocument.Parse(generated);
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        foreach (var ((schemaName, property), enumType) in OpenApiContract.EnumFields)
        {
            var values = schemas.GetProperty(schemaName).GetProperty("properties")
                .GetProperty(property).GetProperty("enum").EnumerateArray()
                .Select(x => x.GetString()!).ToHashSet();
            Assert.Equal(Enum.GetNames(enumType).ToHashSet(), values);
        }

        var reason = schemas.GetProperty("EndSessionRequest").GetProperty("properties")
            .GetProperty("reason").GetProperty("enum").EnumerateArray()
            .Select(x => x.GetString()!).ToHashSet();
        Assert.Equal(
            new[] { nameof(SessionStatus.Completed), nameof(SessionStatus.Cancelled) }.ToHashSet(),
            reason);
    }

    [Fact]
    public async Task Requests_require_only_explicit_fields_and_bound_list_query()
    {
        await using var app = BuildApp("Development");
        var generated = await GenerateNormalizedAsync(app);

        using var document = JsonDocument.Parse(generated);
        var root = document.RootElement;
        var schemas = root.GetProperty("components").GetProperty("schemas");

        static HashSet<string> Required(JsonElement schema) => schema.GetProperty("required")
            .EnumerateArray().Select(x => x.GetString()!).ToHashSet();

        // StartSessionRequest: workItemId bat buoc, plannedSeconds tuy chon.
        var start = schemas.GetProperty("StartSessionRequest");
        var startRequired = Required(start);
        Assert.Contains("workItemId", startRequired);
        Assert.DoesNotContain("plannedSeconds", startRequired);
        Assert.False(start.GetProperty("properties").GetProperty("workItemId").GetProperty("nullable").GetBoolean());

        // SessionEventInput: chi 4 field bat buoc.
        var events = schemas.GetProperty("SessionEventInput");
        Assert.Equal(
            new[] { "clientEventId", "type", "source", "clientTs" }.ToHashSet(),
            Required(events));

        // RecordSessionEventsRequest.events: 1..200 phan tu.
        var eventsArray = schemas.GetProperty("RecordSessionEventsRequest")
            .GetProperty("properties").GetProperty("events");
        Assert.Equal(1, eventsArray.GetProperty("minItems").GetInt32());
        Assert.Equal(200, eventsArray.GetProperty("maxItems").GetInt32());

        // GET /work-items: page/pageSize khong required, co min/max/default.
        var parameters = root.GetProperty("paths").GetProperty("/work-items")
            .GetProperty("get").GetProperty("parameters");
        JsonElement Query(string name) =>
            parameters.EnumerateArray().Single(p => p.GetProperty("name").GetString() == name);

        foreach (var name in new[] { "page", "pageSize" })
        {
            var parameter = Query(name);
            Assert.False(
                parameter.TryGetProperty("required", out var required) && required.GetBoolean(),
                $"{name} khong duoc required.");
        }

        var page = Query("page").GetProperty("schema");
        Assert.Equal(1d, page.GetProperty("minimum").GetDouble());
        Assert.Equal(1, page.GetProperty("default").GetInt32());
        var pageSize = Query("pageSize").GetProperty("schema");
        Assert.Equal(1d, pageSize.GetProperty("minimum").GetDouble());
        Assert.Equal(100d, pageSize.GetProperty("maximum").GetDouble());
        Assert.Equal(20, pageSize.GetProperty("default").GetInt32());
    }

    private static async Task<string> GenerateNormalizedAsync(WebApplication app)
    {
        await app.StartAsync();
        try
        {
            var generator = app.Services.GetRequiredService<IOpenApiDocumentGenerator>();
            var document = await generator.GenerateAsync(OpenApiExport.DocumentName);
            return OpenApiExport.Normalize(document.ToJson());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static WebApplication BuildApp(string environmentName)
    {
        var entries = new Dictionary<string, string?>
        {
            ["ConnectionStrings:FocusDb"] =
                "Host=127.0.0.1;Port=1;Database=focus_test;Username=focus;Password=test-only;Timeout=2",
            ["Jwt:Key"] = new string('k', 48),
            ["Jwt:Issuer"] = "Focus",
            ["Jwt:Audience"] = "Focus.App",
            ["Jwt:AccessMinutes"] = "30",
            ["Jwt:RefreshDays"] = "30",
            // Không khởi động worker timeout: test này không chạm DB.
            ["SessionTimeout:Enabled"] = "false",
            ["urls"] = "http://127.0.0.1:0",
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environmentName });
        // Co lap config test nhu BootstrapTests: loai moi nguon ke thua truoc khi nap in-memory.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(entries);
        builder.Services.AddProjectDependencies(builder.Configuration);
        builder.Services.AddProjectServices();
        builder.Services.AddProjectOpenApi();
        var app = builder.Build();
        app.MapProjectEndpoints();
        return app;
    }
}
