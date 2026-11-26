using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace Focus.Tests;

// Fixture riêng: hạ DB về M2 rồi nâng lên M3, không đụng DB class khác.
[Trait("Category", "Integration")]
public sealed class SessionMigrationUpgradeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Password = "Test-Password-123456";

    [Fact]
    public async Task Upgrade_from_m2_with_data_preserves_everything()
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        using var client = fixture.Factory.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/auth/register",
            new { email, password = Password, displayName = "Upgrader" })).StatusCode);
        var pair = await (await client.PostAsJsonAsync("/auth/login",
            new { email, password = Password }))
            .Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        Assert.NotNull(pair?.AccessToken);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        var item = await (await client.PostAsJsonAsync("/work-items",
            new { title = "Keep me", type = "Coding", complexity = "S" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var itemId = item.GetProperty("id").GetGuid();

        var userBefore = await db.Users.AsNoTracking().Where(x => x.Email == email)
            .Select(x => new { x.Id, x.Email, x.DisplayName, x.Seed, x.PasswordHash }).SingleAsync();
        var itemBefore = await db.WorkItems.AsNoTracking().Where(x => x.Id == itemId)
            .Select(x => new { x.Id, x.Title, x.Status }).SingleAsync();

        // Seed using the current application before downgrading: the current
        // WorkItem model contains M4 columns that do not exist in an M2 schema.
        await db.Database.MigrateAsync("20260921040853_M2_WorkItems");
        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();

        var userAfter = await db.Users.AsNoTracking().Where(x => x.Email == email)
            .Select(x => new { x.Id, x.Email, x.DisplayName, x.Seed, x.PasswordHash }).SingleAsync();
        var itemAfter = await db.WorkItems.AsNoTracking().Where(x => x.Id == itemId)
            .Select(x => new { x.Id, x.Title, x.Status }).SingleAsync();
        Assert.Equal(userBefore, userAfter);
        Assert.Equal(itemBefore, itemAfter);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(7, db.Model.GetEntityTypes().Count());

        using var started = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = itemId });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
    }
}
