using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Focus.Tests;

// CORS chỉ áp cho Expo web; app native không bị chặn. Các test dùng DB không tới
// được giống ResilienceTests nên không phụ thuộc Docker/cổng/secret thật.
public sealed class CorsAllowedOriginTests
{
    [Fact]
    public async Task Preflight_from_allowed_origin_returns_allow_origin_and_is_not_blocked()
    {
        using var factory = new CorsEnabledApi();
        using var client = factory.CreateClient();
        using var request = Preflight("http://localhost:8081");

        using var response = await client.SendAsync(request);

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual((HttpStatusCode)429, response.StatusCode);
        Assert.True(response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.OK,
            $"Unexpected preflight status {response.StatusCode}");
        Assert.Equal("http://localhost:8081", AllowOrigin(response));
    }

    [Fact]
    public async Task Actual_request_from_allowed_origin_carries_allow_origin()
    {
        using var factory = new CorsEnabledApi();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/register")
        {
            Content = JsonContent.Create(new { email = "bad", password = "x", displayName = "" })
        };
        request.Headers.Add("Origin", "http://localhost:8081");

        using var response = await client.SendAsync(request);

        Assert.Equal("http://localhost:8081", AllowOrigin(response));
    }

    [Fact]
    public async Task Preflight_from_unknown_origin_has_no_allow_origin()
    {
        using var factory = new CorsEnabledApi();
        using var client = factory.CreateClient();
        using var request = Preflight("http://evil.example");

        using var response = await client.SendAsync(request);

        Assert.Null(AllowOrigin(response));
    }

    private static HttpRequestMessage Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/auth/register");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
        return request;
    }

    private static string? AllowOrigin(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values) ? values.FirstOrDefault() : null;

    private sealed class CorsEnabledApi : WebApplicationFactory<WebApis.Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            var settings = TestSettings.UnreachableDb();
            settings["Cors:AllowedOrigins:0"] = "http://localhost:8081";
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        }
    }
}

public sealed class CorsDisabledByDefaultTests
{
    [Fact]
    public async Task Empty_config_emits_no_cors_headers()
    {
        using var factory = new CorsDisabledApi();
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
    }

    private sealed class CorsDisabledApi : WebApplicationFactory<WebApis.Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            foreach (var (key, value) in TestSettings.UnreachableDb())
                builder.UseSetting(key, value);
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(TestSettings.UnreachableDb()));
        }
    }
}
