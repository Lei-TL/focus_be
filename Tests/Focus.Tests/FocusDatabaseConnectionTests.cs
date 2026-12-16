using Infrastructure;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Focus.Tests;

public sealed class FocusDatabaseConnectionTests
{
    [Fact]
    public void Managed_url_supports_escaped_credentials_without_changing_connection_options()
    {
        var result = Resolve(null, "postgresql://user%40demo:test%3A%3B%40%22%2B@dpg-test-a:5443/demo%20db");
        Assert.Equal("dpg-test-a", result.Host);
        Assert.Equal(5443, result.Port);
        Assert.Equal("user@demo", result.Username);
        Assert.Equal("test:;@\"+", result.Password);
        Assert.Equal("demo db", result.Database);
        Assert.Equal(SslMode.Require, result.SslMode);
        Assert.Equal(5, result.Timeout);
    }

    [Fact]
    public void Managed_url_defaults_to_postgres_port() =>
        Assert.Equal(5432, Resolve(null, "postgresql://demo:test@dpg-test-a/demo").Port);

    [Fact]
    public void Explicit_focus_connection_takes_precedence() =>
        Assert.Equal("localhost", Resolve("Host=localhost;Database=demo", "not a URI").Host);

    [Theory]
    [InlineData("https://demo:private-marker@dpg-test-a/db")]
    [InlineData("postgresql://demo:private-marker@dpg-test-a.example.org/db")]
    [InlineData("postgresql://demo@dpg-test-a/private-marker")]
    [InlineData("postgresql://demo:private-marker@dpg-test-a/db?sslmode=disable")]
    [InlineData("postgresql://demo:private-marker@dpg-test-a/db#fragment")]
    [InlineData("postgresql://demo:private-marker@dpg-test-a/db%2Fname")]
    [InlineData("postgresql://demo:private-marker%00@dpg-test-a/db")]
    [InlineData("postgresql://demo:private-marker@dpg-test-a/")]
    public void Invalid_uri_fails_without_disclosing_values(string url)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Resolve(null, url));
        Assert.Contains("DATABASE_URL", error.Message);
        Assert.DoesNotContain("private-marker", error.ToString());
        Assert.Null(error.InnerException);
    }

    private static NpgsqlConnectionStringBuilder Resolve(string? explicitConnection, string? url)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:FocusDb"] = explicitConnection, ["DATABASE_URL"] = url })
            .Build();
        using var services = new ServiceCollection().AddDatabaseService(configuration).BuildServiceProvider();
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        return new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
    }
}
