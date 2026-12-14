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
    public async Task Start_waiting_behind_end_persists_and_returns_a_non_overlapping_start_time()
    {
        var queuedAt = new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
        var releasedAt = queuedAt.AddSeconds(2).AddMicroseconds(123456);
        var clock = new MutableClock(queuedAt);
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var user = new User { Email = Guid.NewGuid() + "@test.invalid", DisplayName = "Locks", PasswordHash = "x" };
        var item = new WorkItem { UserId = user.Id, Title = "Start", Type = TaskType.Coding, Complexity = Complexity.S };
        var first = new Session { UserId = user.Id, WorkItemId = item.Id,
            StartedAtServer = queuedAt.AddMinutes(-10), PlannedSeconds = 900 };
        db.AddRange(user, item, first);
        await db.SaveChangesAsync();

        using var endScope = fixture.Factory.Services.CreateScope();
        using var startScope = fixture.Factory.Services.CreateScope();
        var endService = new SessionApplicationService(
            new SessionStore(endScope.ServiceProvider.GetRequiredService<FocusDbContext>()), clock);
        var startService = new SessionApplicationService(
            new SessionStore(startScope.ServiceProvider.GetRequiredService<FocusDbContext>()), clock);

        await using var blocker = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE id = {user.Id} FOR UPDATE");
        var endTask = endService.EndSessionAsync(user.Id, first.Id, SessionStatus.Completed, default);
        await WaitForUserLocks(fixture.ConnectionString, 1);
        var startTask = startService.StartAsync(user.Id, item.Id, 900, default);
        await WaitForUserLocks(fixture.ConnectionString, 2);
        clock.Set(releasedAt);
        await blocker.RollbackAsync();

        var ended = await endTask.WaitAsync(TimeSpan.FromSeconds(15));
        var started = await startTask.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(EndSessionOutcome.Ended, ended.Outcome);
        Assert.Equal(StartSessionOutcome.Started, started.Outcome);
        var rows = await db.Sessions.AsNoTracking().Where(x => x.UserId == user.Id).ToListAsync();
        var previous = rows.Single(x => x.Id == first.Id);
        var active = Assert.Single(rows, x => x.Status == SessionStatus.Active);
        Assert.Equal(started.Detail!.SessionId, active.Id);
        Assert.Equal(releasedAt, previous.EndedAtServer);
        Assert.Equal(previous.EndedAtServer, ended.Detail!.ServerEndTime);
        Assert.True(active.StartedAtServer >= previous.EndedAtServer,
            $"A ended at {previous.EndedAtServer:O}, B started at {active.StartedAtServer:O}");
        Assert.Equal(releasedAt, active.StartedAtServer);
        Assert.Equal(active.StartedAtServer, started.Detail.ServerStartTime);
    }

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
    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private long ticks = now.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Set(DateTimeOffset value) => Interlocked.Exchange(ref ticks, value.UtcTicks);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
}
