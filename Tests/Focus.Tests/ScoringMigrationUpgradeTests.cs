using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.UserModule.Contracts;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class ScoringMigrationUpgradeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Upgrade_from_m3_preserves_session_and_initializes_unscored_fields()
    {
        using var client = fixture.Factory.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        const string password = "Test-Password-123456";
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/auth/register",
            new { email, password, displayName = "Migration" })).StatusCode);
        var pair = await (await client.PostAsJsonAsync("/auth/login", new { email, password })).Content.ReadFromJsonAsync<TokenPair>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        var item = await (await client.PostAsJsonAsync("/work-items", new { title = "Before M4", type = "Coding", complexity = "S" })).Content.ReadFromJsonAsync<JsonElement>();
        var itemId = item.GetProperty("id").GetGuid();
        var session = await (await client.PostAsJsonAsync("/sessions/start", new { workItemId = itemId })).Content.ReadFromJsonAsync<JsonElement>();
        var sessionId = session.GetProperty("sessionId").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        await db.Database.MigrateAsync("20260922060736_M3_Sessions");
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();
        var after = await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
        Assert.Equal(itemId, after.WorkItemId);
        Assert.Equal(Domain.Enums.ScoringStatus.NotScored, after.ScoringStatus);
        Assert.Equal(0, after.EffectiveSeconds);
        Assert.Equal(0, after.QualityScore);
        Assert.Null(after.CreditedSeconds);
        Assert.Null(after.ScoringLocalDate);
        Assert.Equal(0, (await db.WorkItems.AsNoTracking().SingleAsync(x => x.Id == itemId)).ActualSeconds);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
