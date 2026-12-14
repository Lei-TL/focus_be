using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class ScoringEndIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Password = "Test-Password-123456";
    [Fact]
    public async Task Ending_without_heartbeats_returns_and_persists_missing_evidence()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);
        var ended = await EndAsync(client, session, "Completed");
        Assert.Equal("Scored", ended.GetProperty("scoringStatus").GetString());
        Assert.Equal(0, ended.GetProperty("effectiveSeconds").GetInt32());
        Assert.Equal(0, ended.GetProperty("creditedSeconds").GetInt32());
        Assert.Contains("MissingHeartbeat", ended.GetProperty("scoringFlags").EnumerateArray().Select(x => x.GetString()));
        var retry = await EndAsync(client, session, "Cancelled");
        Assert.Equal(ended.GetProperty("scoringStatus").GetString(), retry.GetProperty("scoringStatus").GetString());
    }

    [Fact]
    public async Task Completed_session_with_evidence_credits_once_and_retry_preserves_score()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Credit once");
        var id = await StartIdAsync(client, item);
        var start = DateTimeOffset.UtcNow.AddMinutes(-10);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var session = await db.Sessions.SingleAsync(x => x.Id == id);
            session.StartedAtServer = start;
            await db.SaveChangesAsync();
        }
        var events = Enumerable.Range(1, 19).Select(i => new {
            clientEventId = Guid.NewGuid(), type = "Heartbeat", source = "Device",
            clientTs = start.AddSeconds(i * 30).ToOffset(TimeSpan.FromHours(7))
        }).ToArray();
        using (var recorded = await client.PostAsJsonAsync($"/sessions/{id}/events", new { events }))
            Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
        var result = await EndAsync(client, id, "Completed");
        var effective = result.GetProperty("effectiveSeconds").GetInt32();
        Assert.InRange(effective, 600, 620);
        Assert.Equal(effective, result.GetProperty("creditedSeconds").GetInt32());
        Assert.InRange(result.GetProperty("qualityScore").GetDouble(), .97, 1);
        Assert.Equal("Scored", result.GetProperty("scoringStatus").GetString());
        var retry = await EndAsync(client, id, "Cancelled");
        Assert.Equal(result.GetProperty("growthDelta").GetDouble(), retry.GetProperty("growthDelta").GetDouble());
        using (var detail = await client.GetAsync($"/sessions/{id}"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            var persisted = await detail.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(result.GetProperty("growthDelta").GetDouble(), persisted.GetProperty("growthDelta").GetDouble());
            Assert.Equal("Scored", persisted.GetProperty("scoringStatus").GetString());
        }
        using (var current = await client.GetAsync("/sessions/current"))
            Assert.Equal(HttpStatusCode.NoContent, current.StatusCode);
        using var verify = fixture.Factory.Services.CreateScope();
        var store = verify.ServiceProvider.GetRequiredService<FocusDbContext>();
        Assert.Equal(effective, (await store.WorkItems.AsNoTracking().SingleAsync(x => x.Id == item)).ActualSeconds);
    }

    [Fact]
    public async Task Daily_cap_counts_previously_credited_seconds_not_effective_seconds()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Partial daily cap");
        var priorId = await StartIdAsync(client, item);
        var start = DateTimeOffset.UtcNow.AddMinutes(-10);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("SELECT set_config('focus.monthly_tree_writer', '1', true)");
            var prior = await db.Sessions.SingleAsync(x => x.Id == priorId);
            var user = await db.Users.SingleAsync(x => x.Id == prior.UserId);
            prior.Status = SessionStatus.Completed;
            prior.EndedAtServer = start;
            prior.GrossSeconds = 28800;
            prior.EffectiveSeconds = 28800;
            prior.CreditedSeconds = 28700;
            prior.ScoringStatus = ScoringStatus.Scored;
            prior.TreeIsValid = true;
            prior.TreeTaskType = TaskType.Coding;
            prior.TreeBranchAttached = false;
            prior.TreeWorkItemTitle = "Prior session";
            prior.ScoringLocalDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
                TimeZoneInfo.FindSystemTimeZoneById(user.TimeZoneId)).DateTime);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        var currentId = await StartIdAsync(client, item);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var current = await db.Sessions.SingleAsync(x => x.Id == currentId);
            current.StartedAtServer = start;
            await db.SaveChangesAsync();
        }
        var events = Enumerable.Range(1, 19).Select(i => new {
            clientEventId = Guid.NewGuid(), type = "Heartbeat", source = "Device",
            clientTs = start.AddSeconds(i * 30)
        }).ToArray();
        using (var response = await client.PostAsJsonAsync($"/sessions/{currentId}/events", new { events }))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var end = await EndAsync(client, currentId, "Completed");
        Assert.InRange(end.GetProperty("effectiveSeconds").GetInt32(), 600, 620);
        Assert.Equal(100, end.GetProperty("creditedSeconds").GetInt32());
        Assert.InRange(end.GetProperty("growthDelta").GetDouble(), 97, 100);
        using var verify = fixture.Factory.Services.CreateScope();
        var store = verify.ServiceProvider.GetRequiredService<FocusDbContext>();
        Assert.Equal(100, (await store.WorkItems.AsNoTracking().SingleAsync(x => x.Id == item)).ActualSeconds);
    }

    [Theory]
    [InlineData("Coding", 1.0)]
    [InlineData("Refactor", 1.0)]
    [InlineData("Debugging", 1.0)]
    [InlineData("Analysis", 0.9)]
    [InlineData("Design", 0.9)]
    [InlineData("Testing", 0.9)]
    [InlineData("CodeReview", 0.8)]
    [InlineData("Documentation", 0.7)]
    [InlineData("Learning", 0.7)]
    public async Task Growth_uses_configured_weight_for_each_work_type(string type, double weight)
    {
        using var client = await AuthenticatedClientAsync();
        using var created = await client.PostAsJsonAsync("/work-items", new { title = type, type, complexity = "S" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var id = await StartIdAsync(client, item);
        var start = DateTimeOffset.UtcNow.AddMinutes(-10);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            (await db.Sessions.SingleAsync(x => x.Id == id)).StartedAtServer = start;
            await db.SaveChangesAsync();
        }
        var events = Enumerable.Range(1, 19).Select(i => new {
            clientEventId = Guid.NewGuid(), type = "Heartbeat", source = "Device", clientTs = start.AddSeconds(i * 30)
        });
        using (var recorded = await client.PostAsJsonAsync($"/sessions/{id}/events", new { events }))
            Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
        var result = await EndAsync(client, id, "Completed");
        var expected = result.GetProperty("creditedSeconds").GetInt32() * weight * result.GetProperty("qualityScore").GetDouble();
        Assert.Equal(expected, result.GetProperty("growthDelta").GetDouble(), precision: 8);
        Assert.True(expected > 0);
    }

    [Fact]
    public async Task Config_error_rolls_back_close_and_retry_can_succeed()
    {
        using var client = await AuthenticatedClientAsync();
        var id = await StartAsync(client);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var ownerId = await db.Sessions.Where(x => x.Id == id).Select(x => x.UserId).SingleAsync();
            var service = new Application.SessionModule.Services.SessionApplicationService(
                new Infrastructure.SessionModule.Persistence.SessionStore(db, new FailingConfig()), TimeProvider.System);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.EndSessionAsync(ownerId, id, SessionStatus.Completed, default));
        }
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var row = await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal(SessionStatus.Active, row.Status);
            Assert.Null(row.EndedAtServer);
            Assert.Equal(ScoringStatus.NotScored, row.ScoringStatus);
        }
        Assert.Equal("Scored", (await EndAsync(client, id, "Completed")).GetProperty("scoringStatus").GetString());
    }

    private sealed class FailingConfig : Application.ScoringModule.Abstractions.IScoringConfigProvider
    {
        public ValueTask<Application.ScoringModule.Contracts.ScoringConfig> GetAsync(CancellationToken ct = default) =>
            ValueTask.FromException<Application.ScoringModule.Contracts.ScoringConfig>(new InvalidOperationException("invalid config"));
        public ValueTask<Application.ScoringModule.Contracts.ScoringConfig> GetAsync(
            Func<CancellationToken, ValueTask<Application.ScoringModule.Contracts.ScoringConfig>> loader, CancellationToken ct = default) => GetAsync(ct);
    }

    [Fact]
    public async Task Status_change_waits_for_owner_lock_used_by_session_start_and_end()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Lock ordering");
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var owner = await db.WorkItems.Where(x => x.Id == item).Select(x => x.UserId).SingleAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE id = {owner} FOR UPDATE");
        var updating = client.PatchAsJsonAsync($"/work-items/{item}/status", new { status = "Done" });
        try
        {
            await using var observer = new NpgsqlConnection(db.Database.GetConnectionString());
            await observer.OpenAsync();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            var observed = false;
            while (DateTime.UtcNow < deadline && !updating.IsCompleted)
            {
                await using var command = observer.CreateCommand();
                command.CommandText = "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() " +
                    "AND wait_event_type = 'Lock' AND query LIKE '%SELECT * FROM users WHERE id =%FOR UPDATE%'";
                if ((long)(await command.ExecuteScalarAsync())! > 0) { observed = true; break; }
                await Task.Delay(25);
            }
            Assert.True(observed, "Status change was not observed waiting on the per-user lock.");
        }
        finally { await tx.RollbackAsync(); }
        using var response = await updating.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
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
