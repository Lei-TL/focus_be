using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using WebApis.Extention;
using Xunit;

namespace Focus.Tests;

// CORS chỉ áp cho Expo web; app native không bị chặn. Các test dùng DB không tới
// được giống ResilienceTests nên không phụ thuộc Docker/cổng/secret thật.
public sealed class CorsAllowedOriginTests
{
    [Fact]
    public async Task Preflight_from_allowed_origin_returns_allow_origin_headers_and_methods()
    {
        using var factory = new CorsApi("http://localhost:8081");
        using var client = factory.CreateClient();
        using var request = CorsTestHelpers.Preflight("http://localhost:8081");

        using var response = await client.SendAsync(request);

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual((HttpStatusCode)429, response.StatusCode);
        Assert.True(response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.OK,
            $"Unexpected preflight status {response.StatusCode}");
        Assert.Equal("http://localhost:8081", CorsTestHelpers.AllowOrigin(response));

        var allowedHeaders = CorsTestHelpers.HeaderValues(response, "Access-Control-Allow-Headers");
        Assert.Contains("authorization", allowedHeaders, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("content-type", allowedHeaders, StringComparer.OrdinalIgnoreCase);

        var allowedMethods = CorsTestHelpers.HeaderValues(response, "Access-Control-Allow-Methods");
        foreach (var method in new[] { "GET", "POST", "PUT", "PATCH", "DELETE" })
            Assert.Contains(method, allowedMethods, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Actual_request_from_allowed_origin_carries_allow_origin()
    {
        using var factory = new CorsApi("http://localhost:8081");
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/register")
        {
            Content = JsonContent.Create(new { email = "bad", password = "x", displayName = "" })
        };
        request.Headers.Add("Origin", "http://localhost:8081");

        using var response = await client.SendAsync(request);

        Assert.Equal("http://localhost:8081", CorsTestHelpers.AllowOrigin(response));
    }

    [Fact]
    public async Task Preflight_from_unknown_origin_has_no_allow_origin_while_allowed_origin_does()
    {
        using var factory = new CorsApi("http://localhost:8081");
        using var client = factory.CreateClient();

        // Positive control cùng factory: nếu CORS không hề chạy, assertion này đỏ
        // thay vì test "không có header" xanh giả.
        using var control = CorsTestHelpers.Preflight("http://localhost:8081");
        using var controlResponse = await client.SendAsync(control);
        Assert.Equal("http://localhost:8081", CorsTestHelpers.AllowOrigin(controlResponse));

        using var unknown = CorsTestHelpers.Preflight("http://evil.example");
        using var unknownResponse = await client.SendAsync(unknown);
        Assert.Null(CorsTestHelpers.AllowOrigin(unknownResponse));
    }

    [Fact]
    public async Task Blank_config_entries_are_ignored_and_blank_origin_gets_no_cors_headers()
    {
        using var factory = new CorsApi("http://localhost:8081", "", "   ");
        using var client = factory.CreateClient();

        // Positive control: origin hợp lệ vẫn hoạt động dù danh sách có entry rỗng.
        using var control = CorsTestHelpers.Preflight("http://localhost:8081");
        using var controlResponse = await client.SendAsync(control);
        Assert.Equal("http://localhost:8081", CorsTestHelpers.AllowOrigin(controlResponse));

        using var blank = new HttpRequestMessage(HttpMethod.Get, "/health");
        blank.Headers.TryAddWithoutValidation("Origin", "   ");
        using var blankResponse = await client.SendAsync(blank);
        Assert.Null(CorsTestHelpers.AllowOrigin(blankResponse));
    }
}

public sealed class CorsDisabledByDefaultTests
{
    [Fact]
    public async Task Empty_config_emits_no_cors_headers()
    {
        using var factory = new CorsApi();
        using var client = factory.CreateClient();
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/auth/register");
        preflight.Headers.Add("Origin", "http://localhost:8081");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");

        using var preflightResponse = await client.SendAsync(preflight);
        Assert.False(preflightResponse.Headers.Contains("Access-Control-Allow-Origin"));

        using var health = new HttpRequestMessage(HttpMethod.Get, "/health");
        health.Headers.Add("Origin", "http://localhost:8081");
        using var healthResponse = await client.SendAsync(health);
        Assert.False(healthResponse.Headers.Contains("Access-Control-Allow-Origin"));

        // Positive control trên host có cấu hình origin: cùng assertion phải thấy
        // header, chứng minh test không xanh chỉ vì CORS chưa từng được đăng ký.
        using var enabled = new CorsApi("http://localhost:8081");
        using var enabledClient = enabled.CreateClient();
        using var control = CorsTestHelpers.Preflight("http://localhost:8081");
        using var controlResponse = await enabledClient.SendAsync(control);
        Assert.Equal("http://localhost:8081", CorsTestHelpers.AllowOrigin(controlResponse));
    }
}

public sealed class CorsConfigurationTests
{
    [Fact]
    public void ReadAllowedOrigins_trims_entries_and_drops_blanks()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cors:AllowedOrigins:0"] = " http://localhost:8081 ",
                ["Cors:AllowedOrigins:1"] = "",
                ["Cors:AllowedOrigins:2"] = "   ",
                ["Cors:AllowedOrigins:3"] = "http://127.0.0.1:8081"
            })
            .Build();

        var origins = CorsConfiguration.ReadAllowedOrigins(configuration);

        Assert.Equal(new[] { "http://localhost:8081", "http://127.0.0.1:8081" }, origins);
    }

    [Fact]
    public void ReadAllowedOrigins_returns_empty_when_section_is_missing()
    {
        var configuration = new ConfigurationBuilder().Build();

        Assert.Empty(CorsConfiguration.ReadAllowedOrigins(configuration));
    }
}

internal sealed class CorsApi : WebApplicationFactory<WebApis.Program>
{
    private readonly string[] _origins;

    public CorsApi(params string[] origins) => _origins = origins;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        var settings = TestSettings.UnreachableDb();
        for (var i = 0; i < _origins.Length; i++)
            settings[$"Cors:AllowedOrigins:{i}"] = _origins[i];
        foreach (var (key, value) in settings)
            builder.UseSetting(key, value);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        builder.ConfigureServices(TestSettings.RemoveStartupSeederForUnreachableDbTest);
    }
}

internal static class CorsTestHelpers
{
    public static HttpRequestMessage Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/auth/register");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
        return request;
    }

    public static string? AllowOrigin(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values) ? values.FirstOrDefault() : null;

    public static string[] HeaderValues(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values)
            ? values.SelectMany(x => x.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToArray()
            : [];
}
