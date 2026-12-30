using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using Domain.Enums;
using Infrastructure.Persistence;
using Infrastructure.SessionModule.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class SessionDetailIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Password = "Test-Password-123456";
    private const int PlannedSeconds = 900;
    // D4: mốc chính sách timeout = StartedAtServer + PlannedSeconds + 7200 giây.
    private static readonly DateTimeOffset Baseline = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PolicyEnd = Baseline.AddSeconds(PlannedSeconds + 7200);

    [Fact]
    public async Task Detail_returns_active_owner_with_null_end_and_gross()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Detail active");
        var sessionId = await StartIdAsync(client, item, plannedSeconds: 1800);

        using var response = await client.GetAsync($"/sessions/{sessionId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore, "200 phai co Cache-Control: no-store.");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(sessionId, body.GetProperty("sessionId").GetGuid());
        Assert.Equal(item, body.GetProperty("workItemId").GetGuid());
        Assert.Equal("Active", body.GetProperty("status").GetString());
        Assert.Equal(1800, body.GetProperty("plannedSeconds").GetInt32());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("serverEndTime").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("grossSeconds").ValueKind);
        Assert.Equal(TimeSpan.Zero, body.GetProperty("serverStartTime").GetDateTimeOffset().Offset);
        // Không lộ userId/token/events; scoring chưa được tính khi Active.
        Assert.Equal(JsonValueKind.Null, body.GetProperty("effectiveSeconds").ValueKind);
        Assert.Equal("NotScored", body.GetProperty("scoringStatus").GetString());
        Assert.Equal("unknown", body.GetProperty("treeStatus").GetString());
        Assert.Equal("unknown", body.GetProperty("placement").GetString());
        foreach (var key in new[] { "scoringLocalDate", "taskTypeAtScoring", "workItemTitleAtScoring",
            "projectNameAtScoring", "dailyCapApplied" })
            Assert.Equal(JsonValueKind.Null, body.GetProperty(key).ValueKind);
        Assert.Equal(
            new HashSet<string> { "sessionId", "workItemId", "status", "serverStartTime",
                "serverEndTime", "plannedSeconds", "grossSeconds", "effectiveSeconds", "qualityScore",
                "growthDelta", "creditedSeconds", "scoringStatus", "scoringFlags",
                "scoringLocalDate", "treeStatus", "placement", "taskTypeAtScoring", "workItemTitleAtScoring",
                "projectNameAtScoring", "dailyCapApplied", "notes" },
            body.EnumerateObject().Select(p => p.Name).ToHashSet());
        var notes = body.GetProperty("notes");
        Assert.Equal(0, notes.GetProperty("version").GetInt32());
        Assert.Equal(0, notes.GetProperty("contextVersion").GetInt32());
        foreach (var key in new[] { "quickNote", "done", "nextAction" })
            Assert.Equal(JsonValueKind.Null, notes.GetProperty(key).ValueKind);
    }

    [Theory]
    [InlineData("Completed")]
    [InlineData("Cancelled")]
    public async Task Detail_returns_closed_status_from_persisted_state(string reason)
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Detail closed " + reason);
        var sessionId = await StartIdAsync(client, item);
        var ended = await EndAsync(client, sessionId, reason);

        using var response = await client.GetAsync($"/sessions/{sessionId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(reason, body.GetProperty("status").GetString());
        Assert.Equal(ended.GetProperty("sessionId").GetGuid(), body.GetProperty("sessionId").GetGuid());
        Assert.Equal(ended.GetProperty("workItemId").GetGuid(), body.GetProperty("workItemId").GetGuid());
        Assert.Equal(ended.GetProperty("serverStartTime").GetDateTimeOffset(),
            body.GetProperty("serverStartTime").GetDateTimeOffset());
        Assert.Equal(ended.GetProperty("serverEndTime").GetDateTimeOffset(),
            body.GetProperty("serverEndTime").GetDateTimeOffset());
        Assert.Equal(ended.GetProperty("plannedSeconds").GetInt32(),
            body.GetProperty("plannedSeconds").GetInt32());
        Assert.Equal(ended.GetProperty("grossSeconds").GetInt32(),
            body.GetProperty("grossSeconds").GetInt32());
    }

    [Fact]
    public async Task Detail_closed_zero_second_session_returns_zero_not_null()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Detail zero");
        var sessionId = await StartIdAsync(client, item);

        DateTimeOffset started;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var row = await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
            started = row.StartedAtServer;
            var service = new SessionApplicationService(new SessionStore(db), new FixedClock(started));
            var (outcome, _) = await service.EndSessionAsync(
                row.UserId, sessionId, SessionStatus.Completed, default);
            Assert.Equal(EndSessionOutcome.Ended, outcome);
        }

        using var response = await client.GetAsync($"/sessions/{sessionId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Completed", body.GetProperty("status").GetString());
        Assert.Equal(started, body.GetProperty("serverStartTime").GetDateTimeOffset());
        Assert.Equal(started, body.GetProperty("serverEndTime").GetDateTimeOffset());
        Assert.Equal(0, body.GetProperty("grossSeconds").GetInt32());
        Assert.Equal("invalid", body.GetProperty("treeStatus").GetString());
        Assert.False(body.GetProperty("dailyCapApplied").GetBoolean());
    }

    [Fact]
    public async Task Detail_missing_foreign_and_empty_return_404_without_leaking()
    {
        using var client = await AuthenticatedClientAsync();
        using var other = await AuthenticatedClientAsync();
        var foreignItem = await CreateIdAsync(other, "Foreign detail");
        var foreignSession = await StartIdAsync(other, foreignItem);

        using var foreign = await client.GetAsync($"/sessions/{foreignSession}");
        using var missing = await client.GetAsync($"/sessions/{Guid.CreateVersion7()}");
        using var empty = await client.GetAsync($"/sessions/{Guid.Empty}");

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, empty.StatusCode);
        var foreignBody = await foreign.Content.ReadAsStringAsync();
        var missingBody = await missing.Content.ReadAsStringAsync();
        // Missing/foreign không phân biệt được và không rò sessionId người khác.
        Assert.Equal(missingBody, foreignBody);
        Assert.DoesNotContain(foreignSession.ToString(), foreignBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Detail_malformed_uuid_returns_400()
    {
        using var client = await AuthenticatedClientAsync();
        using var response = await client.GetAsync("/sessions/not-a-guid");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Detail_requires_authentication()
    {
        using var client = fixture.Factory.CreateClient();
        using var response = await client.GetAsync($"/sessions/{Guid.CreateVersion7()}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Detail_after_end_is_stable_when_end_retried_with_other_reason()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Detail retry");
        var sessionId = await StartIdAsync(client, item);

        await EndAsync(client, sessionId, "Completed");
        var afterFirst = await GetDetailAsync(client, sessionId);

        await EndAsync(client, sessionId, "Cancelled");
        var afterRetry = await GetDetailAsync(client, sessionId);

        Assert.Equal(afterFirst.GetProperty("status").GetString(),
            afterRetry.GetProperty("status").GetString());
        Assert.Equal(afterFirst.GetProperty("serverEndTime").GetDateTimeOffset(),
            afterRetry.GetProperty("serverEndTime").GetDateTimeOffset());
        Assert.Equal(afterFirst.GetProperty("grossSeconds").GetInt32(),
            afterRetry.GetProperty("grossSeconds").GetInt32());
    }

    [Fact]
    public async Task Detail_after_timeout_uses_worker_timestamp_not_get_time()
    {
        using var client = await AuthenticatedClientAsync();
        using var created = await client.PostAsJsonAsync("/work-items", new
        {
            title = "Detail timeout", type = "Coding", complexity = "S", devContext = new { projectName = "Timeout" }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var sessionId = await StartIdAsync(client, item, plannedSeconds: PlannedSeconds);

        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE sessions SET started_at_server = {0} WHERE id = {1}", Baseline, sessionId);
        }
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var scanner = new SessionTimeoutService(
                new SessionStore(db), new FixedClock(PolicyEnd.AddSeconds(5)));
            Assert.Equal(1, await scanner.ScanOnceAsync(default));
        }

        using var response = await client.GetAsync($"/sessions/{sessionId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Cancelled", body.GetProperty("status").GetString());
        Assert.Equal(PolicyEnd, body.GetProperty("serverEndTime").GetDateTimeOffset());
        Assert.Equal("cancelled", body.GetProperty("treeStatus").GetString());
        Assert.Equal("pending", body.GetProperty("placement").GetString());
        Assert.Equal("Coding", body.GetProperty("taskTypeAtScoring").GetString());
        Assert.Equal("Detail timeout", body.GetProperty("workItemTitleAtScoring").GetString());
        Assert.Equal("Timeout", body.GetProperty("projectNameAtScoring").GetString());
        Assert.False(body.GetProperty("dailyCapApplied").GetBoolean());
        Assert.Equal("2026-01-01", body.GetProperty("scoringLocalDate").GetString());
        Assert.Equal(PlannedSeconds + 7200, body.GetProperty("grossSeconds").GetInt32());
        Assert.True(body.GetProperty("serverEndTime").GetDateTimeOffset() < DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Detail_reads_expired_active_without_mutating_state()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Detail expired");
        var sessionId = await StartIdAsync(client, item);

        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var past = DateTimeOffset.UtcNow.AddSeconds(-20000);
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE sessions SET started_at_server = {0}, planned_seconds = {1} WHERE id = {2}",
                past, PlannedSeconds, sessionId);
        }

        var before = await ReadSnapshotAsync(sessionId);
        using var response = await client.GetAsync($"/sessions/{sessionId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Active", body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("serverEndTime").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("grossSeconds").ValueKind);

        var after = await ReadSnapshotAsync(sessionId);
        Assert.Equal(SessionStatus.Active, after.Status);
        Assert.Equal(before.StartedAtServer, after.StartedAtServer);
        Assert.Equal(before.PlannedSeconds, after.PlannedSeconds);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Null(after.EndedAtServer);
        Assert.Equal(0, after.GrossSeconds);
        Assert.Equal(0, before.EventCount);
        Assert.Equal(0, after.EventCount);
    }

    [Fact]
    public async Task Concurrent_detail_and_end_never_mix_closed_status_with_null_end()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Detail race");
        var sessionId = await StartIdAsync(client, item);

        var endTask = client.PostAsJsonAsync($"/sessions/{sessionId}/end", new { reason = "Completed" });
        var getTasks = Enumerable.Range(0, 5)
            .Select(_ => client.GetAsync($"/sessions/{sessionId}")).ToArray();
        var responses = await Task.WhenAll(getTasks.Append(endTask));

        for (var i = 0; i < getTasks.Length; i++)
        {
            using var get = responses[i];
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            var body = await get.Content.ReadFromJsonAsync<JsonElement>();
            var status = body.GetProperty("status").GetString();
            var endNull = body.GetProperty("serverEndTime").ValueKind == JsonValueKind.Null;
            var grossNull = body.GetProperty("grossSeconds").ValueKind == JsonValueKind.Null;
            if (status == "Active")
            {
                Assert.True(endNull, "Active phai co serverEndTime null.");
                Assert.True(grossNull, "Active phai co grossSeconds null.");
            }
            else
            {
                Assert.False(endNull, "Phien dong phai co serverEndTime.");
                Assert.False(grossNull, "Phien dong phai co grossSeconds.");
            }
        }
        using var end = responses[^1];
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);

        // GET sau commit phản ánh kết quả cuối.
        var after = await GetDetailAsync(client, sessionId);
        Assert.Equal("Completed", after.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, after.GetProperty("serverEndTime").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, after.GetProperty("grossSeconds").ValueKind);
    }

    [Fact]
    public async Task Current_literal_route_is_not_shadowed_by_detail()
    {
        using var client = await AuthenticatedClientAsync();
        // Không có phiên Active -> current trả 204, không bị bắt thành UUID -> 400.
        using (var none = await client.GetAsync("/sessions/current"))
            Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);

        var item = await CreateIdAsync(client, "Current literal");
        var sessionId = await StartIdAsync(client, item);
        using (var active = await client.GetAsync("/sessions/current"))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
            var body = await active.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(sessionId, body.GetProperty("sessionId").GetGuid());
        }
    }

    [Fact]
    public async Task Detail_from_start_location_returns_created_session()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Detail location");
        using var started = await client.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        Assert.NotNull(started.Headers.Location);
        var sessionId = (await started.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("sessionId").GetGuid();
        Assert.Equal($"/sessions/{sessionId}", started.Headers.Location!.ToString());

        using var detail = await client.GetAsync(started.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var body = await detail.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(sessionId, body.GetProperty("sessionId").GetGuid());
    }

    [Fact]
    public async Task Full_lifecycle_flow_start_current_events_end_detail_restart_and_isolation()
    {
        using var client = await AuthenticatedClientAsync();
        using var other = await AuthenticatedClientAsync();

        // start -> Location -> detail
        var item = await CreateIdAsync(client, "Flow");
        using var started = await client.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var sessionId = (await started.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("sessionId").GetGuid();
        Assert.Equal($"/sessions/{sessionId}", started.Headers.Location!.ToString());

        // current thấy phiên Active vừa tạo
        using (var current = await client.GetAsync("/sessions/current"))
        {
            Assert.Equal(HttpStatusCode.OK, current.StatusCode);
            var body = await current.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(sessionId, body.GetProperty("sessionId").GetGuid());
        }

        // events khi Active
        using (var events = await client.PostAsJsonAsync($"/sessions/{sessionId}/events", new
        {
            events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow } }
        }))
            Assert.Equal(HttpStatusCode.OK, events.StatusCode);

        // end -> detail phản ánh persisted
        var ended = await EndAsync(client, sessionId, "Completed");
        var detail = await GetDetailAsync(client, sessionId);
        Assert.Equal("Completed", detail.GetProperty("status").GetString());
        Assert.Equal(ended.GetProperty("serverEndTime").GetDateTimeOffset(),
            detail.GetProperty("serverEndTime").GetDateTimeOffset());
        Assert.Equal(ended.GetProperty("grossSeconds").GetInt32(),
            detail.GetProperty("grossSeconds").GetInt32());

        // current đóng -> 204
        using (var none = await client.GetAsync("/sessions/current"))
            Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);

        // start mới khi phiên cũ đã đóng
        var secondItem = await CreateIdAsync(client, "Flow two");
        using var restart = await client.PostAsJsonAsync("/sessions/start", new { workItemId = secondItem });
        Assert.Equal(HttpStatusCode.Created, restart.StatusCode);
        var secondSession = (await restart.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("sessionId").GetGuid();
        Assert.NotEqual(sessionId, secondSession);

        // owner isolation: user khác đọc phiên này -> 404
        using var foreign = await other.GetAsync($"/sessions/{sessionId}");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    private sealed record SessionSnapshot(DateTimeOffset StartedAtServer, int PlannedSeconds,
        DateTimeOffset? EndedAtServer, int GrossSeconds, SessionStatus Status,
        DateTimeOffset UpdatedAt, int EventCount);

    private async Task<SessionSnapshot> ReadSnapshotAsync(Guid sessionId)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var row = await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
        var events = await db.ActivityEvents.AsNoTracking().CountAsync(x => x.SessionId == sessionId);
        return new SessionSnapshot(row.StartedAtServer, row.PlannedSeconds, row.EndedAtServer,
            row.GrossSeconds, row.Status, row.UpdatedAt, events);
    }

    private static async Task<JsonElement> GetDetailAsync(HttpClient client, Guid sessionId)
    {
        using var response = await client.GetAsync($"/sessions/{sessionId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> EndAsync(HttpClient client, Guid sessionId, string reason)
    {
        using var response = await client.PostAsJsonAsync($"/sessions/{sessionId}/end", new { reason });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<Guid> StartIdAsync(HttpClient client, Guid item, int? plannedSeconds = null)
    {
        using var response = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = item, plannedSeconds });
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
            new { email, password = Password, displayName = "Detailer" })) { }
        var pair = await (await client.PostAsJsonAsync("/auth/login",
            new { email, password = Password }))
            .Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        return client;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
