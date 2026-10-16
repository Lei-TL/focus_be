using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Entities.SessionModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Infrastructure.SessionModule.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class SessionEndIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Password = "Test-Password-123456";

    [Fact]
    public async Task End_completes_with_persisted_times()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);

        using var response = await client.PostAsJsonAsync($"/sessions/{session}/end",
            new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(session, body.GetProperty("sessionId").GetGuid());
        Assert.Equal("Completed", body.GetProperty("status").GetString());
        var start = body.GetProperty("serverStartTime").GetDateTimeOffset();
        var end = body.GetProperty("serverEndTime").GetDateTimeOffset();
        Assert.True(end >= start);
        Assert.True(end <= DateTimeOffset.UtcNow);
        Assert.InRange(body.GetProperty("grossSeconds").GetInt32(), 0, 120);
        Assert.Equal(3000, body.GetProperty("plannedSeconds").GetInt32());
    }

    [Fact]
    public async Task End_cancelled_and_retry_keeps_first_result()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);

        var first = await EndAsync(client, session, "Cancelled");
        Assert.Equal("Cancelled", first.GetProperty("status").GetString());

        var retry = await EndAsync(client, session, "Completed");
        Assert.Equal("Cancelled", retry.GetProperty("status").GetString());
        // Giữ nguyên bản đã lưu: dung sai microsecond do timestamptz cắt precision khi đọc về.
        Assert.True((retry.GetProperty("serverEndTime").GetDateTimeOffset()
            - first.GetProperty("serverEndTime").GetDateTimeOffset()).Duration()
            < TimeSpan.FromMilliseconds(1));
        Assert.Equal(first.GetProperty("grossSeconds").GetInt32(),
            retry.GetProperty("grossSeconds").GetInt32());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Done")]
    public async Task End_rejects_missing_or_unknown_reason(string? reason)
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);
        using var response = await client.PostAsJsonAsync($"/sessions/{session}/end",
            new { reason });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task End_foreign_or_missing_session_returns_404()
    {
        using var client = await AuthenticatedClientAsync();
        using var other = await AuthenticatedClientAsync();
        var foreign = await StartAsync(other);

        using (var foreignEnd = await client.PostAsJsonAsync($"/sessions/{foreign}/end",
            new { reason = "Completed" }))
            Assert.Equal(HttpStatusCode.NotFound, foreignEnd.StatusCode);
        using (var missing = await client.PostAsJsonAsync($"/sessions/{Guid.CreateVersion7()}/end",
            new { reason = "Completed" }))
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task After_end_new_start_allowed_but_delete_still_409()
    {
        using var client = await AuthenticatedClientAsync();
        var first = await CreateIdAsync(client, "First");
        var session = await StartIdAsync(client, first);
        await EndAsync(client, session, "Completed");

        var second = await CreateIdAsync(client, "Second");
        using (var restart = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = second }))
            Assert.Equal(HttpStatusCode.Created, restart.StatusCode);

        using (var deleted = await client.DeleteAsync($"/work-items/{first}"))
            Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
    }

    [Fact]
    public async Task Concurrent_ends_return_same_persisted_result()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);

        var results = await Task.WhenAll(
            client.PostAsJsonAsync($"/sessions/{session}/end", new { reason = "Completed" }),
            client.PostAsJsonAsync($"/sessions/{session}/end", new { reason = "Cancelled" }));
        var bodies = new List<JsonElement>();
        foreach (var r in results)
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            bodies.Add(await r.Content.ReadFromJsonAsync<JsonElement>());
            r.Dispose();
        }
        Assert.True((bodies[0].GetProperty("serverEndTime").GetDateTimeOffset()
            - bodies[1].GetProperty("serverEndTime").GetDateTimeOffset()).Duration()
            < TimeSpan.FromMilliseconds(1));
        Assert.Equal(bodies[0].GetProperty("status").GetString(),
            bodies[1].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Concurrent_events_and_end_keep_valid_order()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);

        var results = await Task.WhenAll(
            client.PostAsJsonAsync($"/sessions/{session}/end", new { reason = "Completed" }),
            client.PostAsJsonAsync($"/sessions/{session}/events", new
            {
                events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow } }
            }));
        var endCode = results[0].StatusCode;
        var eventsCode = results[1].StatusCode;
        results[0].Dispose();
        results[1].Dispose();
        Assert.Equal(HttpStatusCode.OK, endCode);
        Assert.True(eventsCode is HttpStatusCode.OK or HttpStatusCode.Conflict, eventsCode.ToString());

        using var check = await client.PostAsJsonAsync($"/sessions/{session}/events", new
        {
            events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow } }
        });
        Assert.Equal(HttpStatusCode.Conflict, check.StatusCode);
    }

    [Fact]
    public async Task End_requires_authentication()
    {
        using var client = fixture.Factory.CreateClient();
        using var response = await client.PostAsJsonAsync($"/sessions/{Guid.CreateVersion7()}/end",
            new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task End_returns_persisted_values_with_sub_microsecond_clock()
    {
        // F01: clock có tick lẻ dưới microsecond; response đầu, retry và DB phải khớp chính xác.
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Persisted");
        var session = await StartIdAsync(client, item);
        var fixedNow = new DateTimeOffset(2026, 9, 27, 10, 0, 0, TimeSpan.Zero).AddTicks(7);

        Application.SessionModule.Contracts.EndedSessionDetail? first;
        Application.SessionModule.Contracts.EndedSessionDetail? retry;
        DateTimeOffset dbEndedAt;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var service = new Application.SessionModule.Services.SessionApplicationService(
                new SessionStore(db), new FixedClock(fixedNow));
            var owner = (await db.WorkItems.AsNoTracking().SingleAsync(x => x.Id == item)).UserId;
            (var o1, first) = await service.EndSessionAsync(
                owner, session, Domain.Enums.SessionStatus.Completed, default);
            (var o2, retry) = await service.EndSessionAsync(
                owner, session, Domain.Enums.SessionStatus.Cancelled, default);
            Assert.Equal(Application.SessionModule.Contracts.EndSessionOutcome.Ended, o1);
            Assert.Equal(Application.SessionModule.Contracts.EndSessionOutcome.AlreadyClosed, o2);
            db.ChangeTracker.Clear();
            dbEndedAt = (await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == session)).EndedAtServer!.Value;
        }
        Assert.NotNull(first);
        Assert.NotNull(retry);
        Assert.Equal(dbEndedAt, first.ServerEndTime);
        Assert.Equal(dbEndedAt, retry.ServerEndTime);
        Assert.Equal(first.GrossSeconds, retry.GrossSeconds);
        Assert.Equal("Completed", first.Status);
        Assert.Equal("Completed", retry.Status);
    }

    [Fact]
    public async Task Events_before_end_all_precede_ended_timestamp()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);
        using (var posted = await client.PostAsJsonAsync($"/sessions/{session}/events", new
        {
            events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow } }
        }))
            Assert.Equal(HttpStatusCode.OK, posted.StatusCode);

        var ended = await EndAsync(client, session, "Completed");
        var endedAt = ended.GetProperty("serverEndTime").GetDateTimeOffset();

        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var maxServerTs = await db.ActivityEvents.AsNoTracking()
            .Where(x => x.SessionId == session).MaxAsync(x => x.ServerTs);
        Assert.True(maxServerTs <= endedAt);
    }

    [Fact]
    public async Task End_waiting_for_events_lock_uses_time_after_events_commit()
    {
        using var client = await AuthenticatedClientAsync();
        var sessionId = await StartAsync(client);
        const long advisoryLockKey = 814_327_561_902;
        await using var barrierConnection = new NpgsqlConnection(fixture.ConnectionString);
        await barrierConnection.OpenAsync();
        await using (var acquire = barrierConnection.CreateCommand())
        {
            acquire.CommandText = "SELECT pg_advisory_lock(@key)";
            acquire.Parameters.AddWithValue("key", advisoryLockKey);
            await acquire.ExecuteScalarAsync();
        }

        using var setupScope = fixture.Factory.Services.CreateScope();
        var setupDb = setupScope.ServiceProvider.GetRequiredService<FocusDbContext>();
        await setupDb.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION test_wait_for_session_event_barrier() RETURNS trigger AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(814327561902);
                RETURN NEW;
            END; $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_test_wait_for_session_event_barrier
            BEFORE INSERT ON activity_events
            FOR EACH ROW EXECUTE FUNCTION test_wait_for_session_event_barrier();
            """);

        var eventTimeBeforeWait = DateTimeOffset.UtcNow;
        var eventTask = client.PostAsJsonAsync($"/sessions/{sessionId}/events", new
        {
            events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = eventTimeBeforeWait } }
        });
        using var endScope = fixture.Factory.Services.CreateScope();
        var endDb = endScope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var clock = new MutableClock(eventTimeBeforeWait.AddSeconds(-10));
        var endService = new Application.SessionModule.Services.SessionApplicationService(
            new SessionStore(endDb), clock);
        Task<(Application.SessionModule.Contracts.EndSessionOutcome Outcome,
            Application.SessionModule.Contracts.EndedSessionDetail? Detail)>? endTask = null;
        var barrierHeld = true;

        try
        {
            await WaitUntilQueryIsWaitingForLockAsync("%INSERT INTO activity_events%");
            var ownerId = await setupDb.Sessions.AsNoTracking()
                .Where(x => x.Id == sessionId).Select(x => x.UserId).SingleAsync();
            endTask = endService.EndSessionAsync(ownerId, sessionId, SessionStatus.Completed, default);
            await WaitUntilQueryIsWaitingForLockAsync("%FROM sessions%FOR UPDATE%");

            // The event request already captured ServerTs before its INSERT reached the barrier.
            // Advance End's clock while it waits for the row lock held by that Events transaction.
            clock.Set(DateTimeOffset.UtcNow.AddSeconds(1));
            await using (var release = barrierConnection.CreateCommand())
            {
                release.CommandText = "SELECT pg_advisory_unlock(@key)";
                release.Parameters.AddWithValue("key", advisoryLockKey);
                Assert.True((bool)(await release.ExecuteScalarAsync())!);
            }
            barrierHeld = false;
        }
        finally
        {
            if (barrierHeld)
            {
                await using var release = barrierConnection.CreateCommand();
                release.CommandText = "SELECT pg_advisory_unlock(@key)";
                release.Parameters.AddWithValue("key", advisoryLockKey);
                await release.ExecuteScalarAsync();
            }
            await setupDb.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS trg_test_wait_for_session_event_barrier ON activity_events;
                DROP FUNCTION IF EXISTS test_wait_for_session_event_barrier();
                """);
        }

        using var eventsResponse = await eventTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK, eventsResponse.StatusCode);
        Assert.NotNull(endTask);
        var (outcome, detail) = await endTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Application.SessionModule.Contracts.EndSessionOutcome.Ended, outcome);
        Assert.NotNull(detail);

        using var verifyScope = fixture.Factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var savedEvent = await verifyDb.ActivityEvents.AsNoTracking()
            .SingleAsync(x => x.SessionId == sessionId);
        Assert.True(savedEvent.ServerTs <= detail.ServerEndTime);

        using var lateEvent = await client.PostAsJsonAsync($"/sessions/{sessionId}/events", new
        {
            events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = savedEvent.ServerTs } }
        });
        Assert.Equal(HttpStatusCode.Conflict, lateEvent.StatusCode);
        Assert.Equal(1, await verifyDb.ActivityEvents.CountAsync(x => x.SessionId == sessionId));
    }

    [Fact]
    public async Task Events_waiting_for_end_lock_returns_409_without_inserting()
    {
        using var client = await AuthenticatedClientAsync();
        var sessionId = await StartAsync(client);
        const long advisoryLockKey = 814_327_561_903;
        await using var barrierConnection = new NpgsqlConnection(fixture.ConnectionString);
        await barrierConnection.OpenAsync();
        await using (var acquire = barrierConnection.CreateCommand())
        {
            acquire.CommandText = "SELECT pg_advisory_lock(@key)";
            acquire.Parameters.AddWithValue("key", advisoryLockKey);
            await acquire.ExecuteScalarAsync();
        }

        using var setupScope = fixture.Factory.Services.CreateScope();
        var setupDb = setupScope.ServiceProvider.GetRequiredService<FocusDbContext>();
        await setupDb.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION test_wait_for_session_end_barrier() RETURNS trigger AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(814327561903);
                RETURN NEW;
            END; $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_test_wait_for_session_end_barrier
            BEFORE UPDATE ON sessions
            FOR EACH ROW EXECUTE FUNCTION test_wait_for_session_end_barrier();
            """);

        Task<HttpResponseMessage>? endTask = null;
        Task<HttpResponseMessage>? eventsTask = null;
        var barrierHeld = true;
        try
        {
            endTask = client.PostAsJsonAsync($"/sessions/{sessionId}/end",
                new { reason = "Completed" });
            // The UPDATE trigger blocks only after End has acquired the Session row lock.
            await WaitUntilQueryIsWaitingForLockAsync("%UPDATE sessions%");

            eventsTask = client.PostAsJsonAsync($"/sessions/{sessionId}/events", new
            {
                events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow } }
            });
            await WaitUntilQueryIsWaitingForLockAsync("%FROM sessions%FOR UPDATE%");

            await using var release = barrierConnection.CreateCommand();
            release.CommandText = "SELECT pg_advisory_unlock(@key)";
            release.Parameters.AddWithValue("key", advisoryLockKey);
            Assert.True((bool)(await release.ExecuteScalarAsync())!);
            barrierHeld = false;

            using var endResponse = await endTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.OK, endResponse.StatusCode);
            using var eventsResponse = await eventsTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.Conflict, eventsResponse.StatusCode);

            setupDb.ChangeTracker.Clear();
            Assert.Equal(0, await setupDb.ActivityEvents.AsNoTracking()
                .CountAsync(x => x.SessionId == sessionId));
        }
        finally
        {
            if (barrierHeld)
            {
                await using var release = barrierConnection.CreateCommand();
                release.CommandText = "SELECT pg_advisory_unlock(@key)";
                release.Parameters.AddWithValue("key", advisoryLockKey);
                await release.ExecuteScalarAsync();
            }
            await setupDb.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS trg_test_wait_for_session_end_barrier ON sessions;
                DROP FUNCTION IF EXISTS test_wait_for_session_end_barrier();
                """);
        }
    }

    [Fact]
    public async Task End_wins_over_waiting_events_request()
    {
        // Order-controlled End-wins: test holds the session row lock, End queues first,
        // Events queues second; on release PostgreSQL grants the row lock FIFO so End
        // commits Closed before Events re-checks (Events must then see 409, insert nothing).
        using var client = await AuthenticatedClientAsync();
        var sessionId = await StartAsync(client);

        await using var lockConnection = new NpgsqlConnection(fixture.ConnectionString);
        await lockConnection.OpenAsync();
        await using var lockTx = await lockConnection.BeginTransactionAsync();
        await using (var lockCmd = lockConnection.CreateCommand())
        {
            lockCmd.Transaction = lockTx;
            lockCmd.CommandText = "SELECT id FROM sessions WHERE id = @id FOR UPDATE";
            lockCmd.Parameters.AddWithValue("id", sessionId);
            Assert.Equal(sessionId, (Guid)(await lockCmd.ExecuteScalarAsync())!);
        }

        async Task<int> CountWaitingBackendsAsync()
        {
            await using var connection = new NpgsqlConnection(fixture.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT count(*) FROM pg_stat_activity WHERE datname = 'focus_test' AND wait_event_type = 'Lock'";
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }

        async Task WaitForWaitingBackendsAsync(int expected)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                if (await CountWaitingBackendsAsync() >= expected) return;
                await Task.Delay(50);
            }
            throw new TimeoutException($"Expected {expected} waiting backend(s) on the session row lock.");
        }

        var endTask = client.PostAsJsonAsync($"/sessions/{sessionId}/end",
            new { reason = "Completed" });
        var released = false;
        try
        {
            await WaitForWaitingBackendsAsync(1);

            var eventsTask = client.PostAsJsonAsync($"/sessions/{sessionId}/events", new
            {
                events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow } }
            });
            await WaitForWaitingBackendsAsync(2);

            await lockTx.RollbackAsync();
            released = true;

            using var endResponse = await endTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.OK, endResponse.StatusCode);
            var endBody = await endResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Completed", endBody.GetProperty("status").GetString());

            using var eventsResponse = await eventsTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.Conflict, eventsResponse.StatusCode);

            using var scope = fixture.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            Assert.Equal(0, await db.ActivityEvents.AsNoTracking()
                .CountAsync(x => x.SessionId == sessionId));
            var row = await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
            Assert.Equal(SessionStatus.Completed, row.Status);
        }
        finally
        {
            if (!released)
            {
                try { await lockTx.RollbackAsync(); } catch { /* already released */ }
            }
        }
    }

    private async Task WaitUntilQueryIsWaitingForLockAsync(string queryPattern)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT EXISTS (
                    SELECT 1 FROM pg_stat_activity
                    WHERE wait_event_type = 'Lock'
                      AND state = 'active'
                      AND query ILIKE @queryPattern)
                """;
            command.Parameters.AddWithValue("queryPattern", queryPattern);
            if ((bool)(await command.ExecuteScalarAsync())!) return;
            await Task.Delay(20);
        }
        throw new TimeoutException($"Query matching {queryPattern} did not wait on the advisory barrier.");
    }

    [Fact]
    public async Task End_rolls_back_when_session_write_fails()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);

        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE OR REPLACE FUNCTION abort_session_update() RETURNS trigger AS $$
            BEGIN RAISE EXCEPTION 'fault-injection'; END; $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_abort_session_update
            BEFORE UPDATE ON sessions FOR EACH ROW EXECUTE FUNCTION abort_session_update();
            """);
        try
        {
            var error = await Assert.ThrowsAsync<DbUpdateException>(() =>
                client.PostAsJsonAsync($"/sessions/{session}/end", new { reason = "Completed" }));
            Assert.Contains("fault-injection", error.InnerException?.Message);
            db.ChangeTracker.Clear();
            var row = await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == session);
            Assert.Equal(Domain.Enums.SessionStatus.Active, row.Status);
            Assert.Null(row.EndedAtServer);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(
                "DROP TRIGGER IF EXISTS trg_abort_session_update ON sessions; " +
                "DROP FUNCTION IF EXISTS abort_session_update();");
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private long utcTicks = now.UtcDateTime.Ticks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref utcTicks), TimeSpan.Zero);
        public void Set(DateTimeOffset value) => Interlocked.Exchange(ref utcTicks, value.UtcDateTime.Ticks);
    }

    private static async Task<JsonElement> EndAsync(HttpClient client, Guid session, string reason)
    {
        using var response = await client.PostAsJsonAsync($"/sessions/{session}/end",
            new { reason });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<Guid> StartAsync(HttpClient client)
    {
        var item = await CreateIdAsync(client, "Session work");
        return await StartIdAsync(client, item);
    }

    private static async Task<Guid> StartIdAsync(HttpClient client, Guid item)
    {
        using var response = await client.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
    }

    private static async Task<Guid> CreateIdAsync(HttpClient client, string title)
    {
        using var response = await client.PostAsJsonAsync("/work-items",
            new { title, type = "Coding", complexity = "S" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<HttpClient> AuthenticatedClientAsync()
    {
        var client = fixture.Factory.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        using (await client.PostAsJsonAsync("/auth/register",
            new { email, password = Password, displayName = "Ender" })) { }
        var pair = await (await client.PostAsJsonAsync("/auth/login",
            new { email, password = Password }))
            .Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        return client;
    }
}
