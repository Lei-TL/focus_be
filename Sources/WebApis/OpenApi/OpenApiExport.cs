using System.Text;
using System.Text.Json;

namespace WebApis.OpenApi;

// Chuẩn hóa JSON để cùng source luôn ra cùng bytes: sắp xếp key object theo
// thứ tự ordinal (đệ quy), indent 2 spaces, line ending LF, một newline cuối file.
public static class OpenApiExport
{
    public const string DocumentName = "v1";
    public const string ExportArgument = "--export-openapi";
    private const string SolutionFile = "Web_Apis.slnx";
    private const string SolutionDirectory = "Sources";

    // Định vị contracts/openapi.json từ thư mục assembly, không phụ thuộc cwd:
    // đi lên tới thư mục gốc repo (chứa Sources/Web_Apis.slnx). Sai chỗ -> lỗi rõ.
    public static string ResolveContractsPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionDirectory, SolutionFile)))
                return Path.Combine(directory.FullName, "contracts", "openapi.json");
            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Cannot find repository root ({SolutionDirectory}/{SolutionFile}) above {AppContext.BaseDirectory}. " +
            "Run the export from inside the repository.");
    }

    public static string Normalize(string json)
    {
        using var document = JsonDocument.Parse(json);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            WriteSorted(writer, document.RootElement);
        var text = Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal);
        return text.EndsWith('\n') ? text : text + "\n";
    }

    private static void WriteSorted(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteSorted(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    WriteSorted(writer, item);
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}
