using NSwag.Generation;
using WebApis.Extention;
using WebApis.OpenApi;

namespace WebApis;

public partial class Program
{
    public static async Task Main(string[] args)
    {
        if (args.Contains(OpenApiExport.ExportArgument, StringComparer.OrdinalIgnoreCase))
        {
            await ExportOpenApiAsync(args);
            return;
        }

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddHostedService<ScoringSeederHostedService>();
        builder.Services.AddProjectDependencies(builder.Configuration);
        builder.Services.AddProjectServices();
        builder.Services.AddProjectCors(builder.Configuration);
        builder.Services.AddProjectOpenApi();
        var app = builder.Build();
        app.MapProjectEndpoints();
        app.Run();
    }

    // Xuất contracts/openapi.json rồi thoát, không mở kết nối DB (chỉ sinh schema
    // từ metadata, không chạy hosted service hay request nào). Chạy với cấu hình
    // giả qua biến môi trường, xem contracts/README.md.
    private static async Task ExportOpenApiAsync(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddProjectDependencies(builder.Configuration);
        builder.Services.AddProjectServices();
        builder.Services.AddProjectCors(builder.Configuration);
        builder.Services.AddProjectOpenApi();
        await using var app = builder.Build();
        app.MapProjectEndpoints();
        // Sinh sau StartAsync giống ExportSwaggerDocsAndExitAsync chính thức,
        // để ApiExplorer thấy đủ endpoint rồi mới dừng host.
        await app.StartAsync();
        try
        {
            var generator = app.Services.GetRequiredService<IOpenApiDocumentGenerator>();
            var document = await generator.GenerateAsync(OpenApiExport.DocumentName);
            var json = OpenApiExport.Normalize(document.ToJson());
            var path = OpenApiExport.ResolveContractsPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, json);
            Console.WriteLine($"exported openapi to: {path}");
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
