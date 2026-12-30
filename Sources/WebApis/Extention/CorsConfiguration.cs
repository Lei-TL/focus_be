using Microsoft.Extensions.Configuration;

namespace WebApis.Extention;

// Đọc danh sách origin được phép từ cấu hình `Cors:AllowedOrigins`.
// Rỗng = không bật CORS (mặc định an toàn, ví dụ Production không cấu hình).
public static class CorsConfiguration
{
    public const string SectionPath = "Cors:AllowedOrigins";

    public static string[] ReadAllowedOrigins(IConfiguration configuration) =>
        configuration.GetSection(SectionPath).Get<string[]>()
            ?.Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .ToArray() ?? [];
}
