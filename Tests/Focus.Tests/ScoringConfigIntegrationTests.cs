using Infrastructure.Persistence;
using Infrastructure.ScoringModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class ScoringConfigIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Startup_seeds_missing_keys_without_overwriting_custom_values()
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        Assert.Equal(16, await db.ConfigEntries.CountAsync());
        var entry = await db.ConfigEntries.SingleAsync(x => x.Key == "GapThresholdSeconds");
        entry.Value = "120";
        await db.SaveChangesAsync();
        await ScoringConfigSeeder.SeedAsync(db, CancellationToken.None);
        await ScoringConfigSeeder.SeedAsync(db, CancellationToken.None);
        db.ChangeTracker.Clear();
        Assert.Equal(16, await db.ConfigEntries.CountAsync());
        Assert.Equal("120", (await db.ConfigEntries.SingleAsync(x => x.Key == "GapThresholdSeconds")).Value);
    }

    [Fact]
    public async Task Cache_refreshes_at_expiry_and_does_not_use_stale_values_on_error()
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var entry = await db.ConfigEntries.SingleAsync(x => x.Key == "BackgroundCapCount");
        entry.Value = "10";
        await db.SaveChangesAsync();
        var clock = new TestClock();
        var provider = new ScoringConfigProvider(fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(), clock);
        Assert.Equal(10, (await provider.GetAsync()).BackgroundCapCount);
        entry.Value = "0";
        await db.SaveChangesAsync();
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(10, (await provider.GetAsync()).BackgroundCapCount);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.GetAsync());
        entry.Value = "20";
        await db.SaveChangesAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ => await provider.GetAsync()));
        Assert.All(results, x => Assert.Equal(20, x.BackgroundCapCount));
        entry.ValueType = "Double";
        await db.SaveChangesAsync();
        clock.Advance(TimeSpan.FromSeconds(60));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.GetAsync());
        entry.ValueType = "Int";
        await db.SaveChangesAsync();
    }

    private sealed class TestClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public void Advance(TimeSpan span) => ticks += span.Ticks;
    }

    [Fact]
    public async Task Seeder_fails_when_migration_has_not_created_config_table()
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        await db.Database.MigrateAsync("20260922060736_M3_Sessions");
        try
        {
            using var host = new MissingTableApi(fixture.ConnectionString, fixture.Key);
            var error = Assert.Throws<Npgsql.PostgresException>(() => host.CreateClient());
            Assert.Equal("42P01", error.SqlState);
        }
        finally
        {
            await db.Database.MigrateAsync();
            await ScoringConfigSeeder.SeedAsync(db, CancellationToken.None);
        }
    }

    private sealed class MissingTableApi(string connection, string key) : WebApplicationFactory<WebApis.Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:FocusDb"] = connection,
                ["Jwt:Key"] = key,
                ["SessionTimeout:Enabled"] = "false"
            };
            foreach (var (name, value) in settings) builder.UseSetting(name, value);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        }
    }

    [Fact]
    public async Task Concurrent_seeders_insert_only_one_row_per_key()
    {
        using var firstScope = fixture.Factory.Services.CreateScope();
        using var secondScope = fixture.Factory.Services.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var second = secondScope.ServiceProvider.GetRequiredService<FocusDbContext>();
        await first.Database.ExecuteSqlRawAsync("DELETE FROM config_entries WHERE key = 'W3'");
        await Task.WhenAll(ScoringConfigSeeder.SeedAsync(first, CancellationToken.None),
            ScoringConfigSeeder.SeedAsync(second, CancellationToken.None));
        Assert.Equal(16, await first.ConfigEntries.CountAsync());
        Assert.Equal(1, await first.ConfigEntries.CountAsync(x => x.Key == "W3"));
    }
}
