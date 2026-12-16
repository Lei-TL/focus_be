using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WebApis.Extention;
using Xunit;

namespace Focus.Tests;

public class ReleaseHealthHeaderTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";

    [Theory]
    [InlineData(Sha, "/health", true)]
    [InlineData(Sha, "/other", false)]
    [InlineData("branch-name", "/health", false)]
    [InlineData("", "/health", false)]
    public async Task Only_health_for_a_known_build_exposes_the_revision(string revision, string path, bool expected)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["RENDER_GIT_COMMIT"] = revision;
        builder.WebHost.UseTestServer();
        builder.Services.Configure<Infrastructure.UserModule.Security.JwtOptions>(o => o.Key = new string('k', 48));
        builder.Services.AddProjectServices();
        await using var app = builder.Build();
        app.MapGet("/health", () => "ok");
        app.MapGet("/other", () => "ok");
        await app.StartAsync();
        using var response = await app.GetTestClient().GetAsync(path);
        response.EnsureSuccessStatusCode();
        Assert.Equal(expected, response.Headers.TryGetValues("X-Focus-Revision", out var values));
        if (expected) Assert.Equal(revision, Assert.Single(values!));
    }
}
