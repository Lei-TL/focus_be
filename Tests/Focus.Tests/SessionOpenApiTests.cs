using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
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
