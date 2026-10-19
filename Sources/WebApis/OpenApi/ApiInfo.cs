namespace WebApis.OpenApi;

public static class ApiInfo
{
    public const string Title = "Focus API";

    // Đọc <Version> trong WebApis.csproj qua assembly version (ổn định, không hash/time).
    public static string Version
    {
        get
        {
            var v = typeof(ApiInfo).Assembly.GetName().Version;
            return v is null ? "0.1.0" : $"{v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}";
        }
    }
}
