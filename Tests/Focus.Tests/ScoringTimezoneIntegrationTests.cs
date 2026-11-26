using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.SessionModule.Services;
using Domain.Enums;
using Infrastructure.Persistence;
using Infrastructure.SessionModule.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class ScoringTimezoneIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Local_day_uses_end_timezone_and_remains_fixed_after_timezone_change()
    {
        using var client = fixture.Factory.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        const string password = "Test-Password-123456";
        using (var registered = await client.PostAsJsonAsync("/auth/register", new { email, password, displayName = "TZ" }))
            Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password });
        var tokens = await login.Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens!.AccessToken);
        using var created = await client.PostAsJsonAsync("/work-items", new { title = "DST", type = "Coding", complexity = "S" });
        var itemId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var started = await client.PostAsJsonAsync("/sessions/start", new { workItemId = itemId });
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        var end = new DateTimeOffset(2026, 11, 1, 6, 30, 0, TimeSpan.Zero);
        Guid ownerId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var row = await db.Sessions.SingleAsync(x => x.Id == id);
            ownerId = row.UserId;
            row.StartedAtServer = end.AddMinutes(-10);
            (await db.Users.SingleAsync(x => x.Id == ownerId)).TimeZoneId = "America/New_York";
            await db.SaveChangesAsync();
            var service = new SessionApplicationService(new SessionStore(db), new FixedClock(end));
            var result = await service.EndSessionAsync(ownerId, id, SessionStatus.Completed, default);
            Assert.Equal(Application.SessionModule.Contracts.EndSessionOutcome.Ended, result.Outcome);
        }
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            Assert.Equal(new DateOnly(2026, 11, 1), (await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == id)).ScoringLocalDate);
            (await db.Users.SingleAsync(x => x.Id == ownerId)).TimeZoneId = "Pacific/Honolulu";
            await db.SaveChangesAsync();
            var service = new SessionApplicationService(new SessionStore(db), new FixedClock(end.AddDays(1)));
            var result = await service.EndSessionAsync(ownerId, id, SessionStatus.Cancelled, default);
            Assert.Equal(Application.SessionModule.Contracts.EndSessionOutcome.AlreadyClosed, result.Outcome);
        }
        using var check = fixture.Factory.Services.CreateScope();
        var verify = check.ServiceProvider.GetRequiredService<FocusDbContext>();
        Assert.Equal(new DateOnly(2026, 11, 1), (await verify.Sessions.AsNoTracking().SingleAsync(x => x.Id == id)).ScoringLocalDate);
    }
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
