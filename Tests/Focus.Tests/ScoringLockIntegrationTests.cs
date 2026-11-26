using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using Domain.Entities.SessionModule;
using Domain.Entities.UserModule;
using Domain.Entities.WorkItemModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Infrastructure.SessionModule.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class ScoringLockIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task End_then_overlapping_start_serializes_and_next_end_cannot_exceed_cap()
    {
        var end = DateTimeOffset.UtcNow.AddSeconds(-1);
        Guid userId, itemId, firstId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var user = new User { Email = Guid.NewGuid() + "@test.invalid", DisplayName = "Locks", PasswordHash = "x", TimeZoneId = "UTC" };
            var item = new WorkItem { UserId = user.Id, Title = "Cap", Type = TaskType.Coding, Complexity = Complexity.S, ActualSeconds = 28700 };
            var prior = new Session { UserId = user.Id, WorkItemId = item.Id, Status = SessionStatus.Completed,
                StartedAtServer = end.AddDays(-1), EndedAtServer = end.AddHours(-1), PlannedSeconds = 900,
                GrossSeconds = 28700, EffectiveSeconds = 28700, CreditedSeconds = 28700,
                ScoringStatus = ScoringStatus.Scored, ScoringLocalDate = DateOnly.FromDateTime(end.UtcDateTime) };
            var first = new Session { UserId = user.Id, WorkItemId = item.Id, StartedAtServer = end.AddMinutes(-10), PlannedSeconds = 900 };
            db.Users.Add(user); db.WorkItems.Add(item); db.Sessions.AddRange(prior, first);
            AddHeartbeats(db, first, end);
            await db.SaveChangesAsync();
            userId = user.Id; itemId = item.Id; firstId = first.Id;
        }
        using var blockerScope = fixture.Factory.Services.CreateScope();
        var blocker = blockerScope.ServiceProvider.GetRequiredService<FocusDbContext>();
        await using var blockerTx = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE id = {userId} FOR UPDATE");
        async Task<(EndSessionOutcome, EndedSessionDetail?)> EndFirst()
        {
            using var scope = fixture.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var service = new SessionApplicationService(new SessionStore(db), new FixedClock(end));
            return await service.EndSessionAsync(userId, firstId, SessionStatus.Completed, default);
        }
        async Task<(StartSessionOutcome, SessionDetail?, Guid)> StartNext()
        {
            using var scope = fixture.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            return await new SessionApplicationService(new SessionStore(db), new FixedClock(end.AddSeconds(1)))
                .StartAsync(userId, itemId, 900, default);
        }
        var endTask = EndFirst();
        Task<(StartSessionOutcome, SessionDetail?, Guid)>? startTask = null;
        try
        {
            await WaitForUserLocks(blocker.Database.GetConnectionString()!, 1);
            startTask = StartNext();
            await WaitForUserLocks(blocker.Database.GetConnectionString()!, 2);
        }
        finally { await blockerTx.RollbackAsync(); }
        var firstResult = await endTask.WaitAsync(TimeSpan.FromSeconds(15));
        var startResult = await startTask!.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(EndSessionOutcome.Ended, firstResult.Item1);
        Assert.Equal(100, firstResult.Item2!.CreditedSeconds);
        Assert.Equal(StartSessionOutcome.Started, startResult.Item1);
        var nextId = startResult.Item2!.SessionId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var next = await db.Sessions.SingleAsync(x => x.Id == nextId);
            next.StartedAtServer = end.AddMinutes(-10);
            AddHeartbeats(db, next, end);
            await db.SaveChangesAsync();
            var service = new SessionApplicationService(new SessionStore(db), new FixedClock(end.AddSeconds(1)));
            var second = await service.EndSessionAsync(userId, nextId, SessionStatus.Completed, default);
            Assert.Equal(0, second.Detail!.CreditedSeconds);
        }
        using var check = fixture.Factory.Services.CreateScope();
        var verify = check.ServiceProvider.GetRequiredService<FocusDbContext>();
        Assert.Equal(28800, (await verify.WorkItems.AsNoTracking().SingleAsync(x => x.Id == itemId)).ActualSeconds);
        Assert.Equal(28800L, await verify.Sessions.Where(x => x.UserId == userId).SumAsync(x => (long?)x.CreditedSeconds) ?? 0);
    }
    private static void AddHeartbeats(FocusDbContext db, Session session, DateTimeOffset server)
    {
        for (int i = 1; i <= 19; i++)
            db.ActivityEvents.Add(new ActivityEvent { SessionId = session.Id, Type = EventType.Heartbeat, Source = EventSource.Device,
                ClientEventId = Guid.NewGuid(), ClientTs = session.StartedAtServer.AddSeconds(i * 30), ServerTs = server });
    }
    private static async Task WaitForUserLocks(string connection, long count)
    {
        await using var observer = new NpgsqlConnection(connection);
        await observer.OpenAsync();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            await using var command = observer.CreateCommand();
            command.CommandText = "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%SELECT * FROM users WHERE id =%FOR UPDATE%'";
            if ((long)(await command.ExecuteScalarAsync())! >= count) return;
            await Task.Delay(25);
        }
        throw new TimeoutException("Expected owner lock waiters not observed.");
    }
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
}
