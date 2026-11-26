using Application.SessionModule.Services;
using Domain.Entities.SessionModule;
using Domain.Entities.UserModule;
using Domain.Entities.WorkItemModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Infrastructure.ScoringModule;
using Infrastructure.SessionModule.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class ScoringSnapshotIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task End_uses_cached_config_then_refreshed_cap_and_weight_after_ttl()
    {
        var clock = new CacheClock();
        var provider = new ScoringConfigProvider(fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(), clock);
        var end = DateTimeOffset.UtcNow;
        Guid userId, itemId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var user = new User { Email = Guid.NewGuid() + "@test.invalid", DisplayName = "Config", PasswordHash = "x" };
            var item = new WorkItem { UserId = user.Id, Title = "Snapshot", Type = TaskType.Coding, Complexity = Complexity.S };
            db.Users.Add(user); db.WorkItems.Add(item); userId = user.Id; itemId = item.Id;
            (await db.ConfigEntries.SingleAsync(x => x.Key == "DailyValidCapSeconds")).Value = "300";
            (await db.ConfigEntries.SingleAsync(x => x.Key == "TypeWeight.Coding")).Value = "0.5";
            await db.SaveChangesAsync();
        }
        async Task<(int Credit, double Growth, double Quality)> CloseOne()
        {
            using var scope = fixture.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var row = new Session { UserId = userId, WorkItemId = itemId, StartedAtServer = end.AddMinutes(-10), PlannedSeconds = 900 };
            db.Sessions.Add(row);
            for (int i = 1; i <= 19; i++)
                db.ActivityEvents.Add(new ActivityEvent { SessionId = row.Id, Type = EventType.Heartbeat, Source = EventSource.Device,
                    ClientEventId = Guid.NewGuid(), ClientTs = row.StartedAtServer.AddSeconds(i * 30), ServerTs = end });
            await db.SaveChangesAsync();
            var service = new SessionApplicationService(new SessionStore(db, provider), new FixedClock(end));
            var result = await service.EndSessionAsync(userId, row.Id, SessionStatus.Completed, default);
            Assert.Equal(Application.SessionModule.Contracts.EndSessionOutcome.Ended, result.Outcome);
            return (result.Detail!.CreditedSeconds!.Value, result.Detail.GrowthDelta, result.Detail.QualityScore);
        }
        var first = await CloseOne();
        Assert.Equal(300, first.Credit);
        Assert.Equal(300 * .5 * first.Quality, first.Growth, 8);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            (await db.ConfigEntries.SingleAsync(x => x.Key == "DailyValidCapSeconds")).Value = "500";
            (await db.ConfigEntries.SingleAsync(x => x.Key == "TypeWeight.Coding")).Value = "0.75";
            await db.SaveChangesAsync();
        }
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(300, (await provider.GetAsync()).DailyValidCapSeconds);
        clock.Advance(TimeSpan.FromSeconds(1));
        var second = await CloseOne();
        Assert.Equal(200, second.Credit);
        Assert.Equal(200 * .75 * second.Quality, second.Growth, 8);
    }
    private sealed class FixedClock(DateTimeOffset value) : TimeProvider { public override DateTimeOffset GetUtcNow() => value; }
    private sealed class CacheClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public void Advance(TimeSpan duration) => ticks += duration.Ticks;
    }
}
