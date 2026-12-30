using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class SessionCurrentIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Password = "Test-Password-123456";

    [Fact]
    public async Task Current_returns_active_snapshot_without_leaking_extra_fields()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Current");
        var sessionId = await StartIdAsync(client, item, plannedSeconds: 1800);

        using var response = await client.GetAsync("/sessions/current");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore, "200 phai co Cache-Control: no-store.");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(sessionId, body.GetProperty("sessionId").GetGuid());
        Assert.Equal(item, body.GetProperty("workItemId").GetGuid());
        Assert.Equal("Active", body.GetProperty("status").GetString());
        Assert.Equal(1800, body.GetProperty("plannedSeconds").GetInt32());
        var started = body.GetProperty("serverStartTime").GetDateTimeOffset();
        var serverNow = body.GetProperty("serverNow").GetDateTimeOffset();
        Assert.Equal(TimeSpan.Zero, started.Offset);
        Assert.Equal(TimeSpan.Zero, serverNow.Offset);
        Assert.True(serverNow >= started);
        Assert.True((DateTimeOffset.UtcNow - serverNow).Duration() < TimeSpan.FromMinutes(1));
        // Không lộ UserId/token/event payload: đúng 6 field của contract.
        Assert.Equal(
            new HashSet<string> { "sessionId", "workItemId", "status", "serverStartTime", "plannedSeconds", "serverNow" },
            body.EnumerateObject().Select(p => p.Name).ToHashSet());
    }

    [Fact]
    public async Task Current_returns_204_without_body_when_no_active_session()
    {
        using var client = await AuthenticatedClientAsync();

        using var response = await client.GetAsync("/sessions/current");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore, "204 phai co Cache-Control: no-store.");
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Current_returns_204_for_closed_session()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Closed");
        var sessionId = await StartIdAsync(client, item);

        using (var ended = await client.PostAsJsonAsync($"/sessions/{sessionId}/end", new { reason = "Completed" }))
            Assert.Equal(HttpStatusCode.OK, ended.StatusCode);

        using var response = await client.GetAsync("/sessions/current");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Current_never_returns_another_users_active_session()
    {
        using var other = await AuthenticatedClientAsync();
        var foreignItem = await CreateIdAsync(other, "Foreign");
        await StartIdAsync(other, foreignItem);

        using var client = await AuthenticatedClientAsync();
        using var response = await client.GetAsync("/sessions/current");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Current_requires_authentication()
    {
        using var client = fixture.Factory.CreateClient();
        using var response = await client.GetAsync("/sessions/current");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Current_reads_expired_active_without_mutating_state()
    {
        // Q3: phiên quá hạn nhưng worker chưa xử lý vẫn Active -> GET 200, không
        // auto-end, không đổi timestamp/status, không thêm event, không ghi UpdatedAt.
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Expired");
        var sessionId = await StartIdAsync(client, item);

        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var past = DateTimeOffset.UtcNow.AddSeconds(-20000);
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE sessions SET started_at_server = {0}, planned_seconds = {1} WHERE id = {2}",
                past, 900, sessionId);
        }

        var before = await ReadSnapshotAsync(sessionId);

        using var response = await client.GetAsync("/sessions/current");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(sessionId, body.GetProperty("sessionId").GetGuid());
        Assert.Equal("Active", body.GetProperty("status").GetString());
        Assert.Equal(900, body.GetProperty("plannedSeconds").GetInt32());

        var after = await ReadSnapshotAsync(sessionId);
        Assert.Equal(SessionStatus.Active, after.Status);
        Assert.Equal(before.StartedAtServer, after.StartedAtServer);
        Assert.Equal(before.PlannedSeconds, after.PlannedSeconds);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Equal(0, before.EventCount);
        Assert.Equal(0, after.EventCount);
    }

    [Fact]
    public async Task Concurrent_get_and_end_stay_consistent()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Race");
        var sessionId = await StartIdAsync(client, item);

        var results = await Task.WhenAll(
            client.GetAsync("/sessions/current"),
            client.PostAsJsonAsync($"/sessions/{sessionId}/end", new { reason = "Completed" }));

        using var get = results[0];
        using var end = results[1];
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        Assert.True(get.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent, get.StatusCode.ToString());
        if (get.StatusCode == HttpStatusCode.OK)
        {
            var body = await get.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(sessionId, body.GetProperty("sessionId").GetGuid());
            Assert.Equal("Active", body.GetProperty("status").GetString());
        }
        else
        {
            Assert.Empty(await get.Content.ReadAsStringAsync());
        }

        // Sau khi end đã commit, GET phải phản ánh trạng thái mới.
        using var after = await client.GetAsync("/sessions/current");
        Assert.Equal(HttpStatusCode.NoContent, after.StatusCode);
    }

    private sealed record SessionSnapshot(DateTimeOffset StartedAtServer, int PlannedSeconds,
        SessionStatus Status, DateTimeOffset UpdatedAt, int EventCount);

    private async Task<SessionSnapshot> ReadSnapshotAsync(Guid sessionId)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var row = await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
        var events = await db.ActivityEvents.AsNoTracking().CountAsync(x => x.SessionId == sessionId);
        return new SessionSnapshot(row.StartedAtServer, row.PlannedSeconds, row.Status, row.UpdatedAt, events);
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
            new { email, password = Password, displayName = "Currenter" })) { }
        var pair = await (await client.PostAsJsonAsync("/auth/login",
            new { email, password = Password }))
            .Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        return client;
    }
}
