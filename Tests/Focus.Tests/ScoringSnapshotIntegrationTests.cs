using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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

[Trait("Category", "Integration")]
public sealed class StoredScoringSnapshotIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    // UTC+7. Phiên từ 23:55 ngày 30/11 đến 00:05 ngày 01/12.
    private static readonly DateTimeOffset MidnightEnd = new(2026, 11, 30, 17, 5, 0, TimeSpan.Zero);

    [Fact]
    public async Task EndDetailTreeAgree()
    {
        using var client = fixture.Factory.CreateClient();
        var (owner, item, version) = await CreateItemAsync(client);
        var ended = await CloseAsync(owner, item, MidnightEnd, SessionStatus.Completed);
        var id = ended.GetProperty("sessionId").GetGuid();
        Assert.Equal("2026-12-01", ended.GetProperty("scoringLocalDate").GetString());
        Assert.Equal("valid", ended.GetProperty("treeStatus").GetString());
        Assert.Equal("pending", ended.GetProperty("placement").GetString());
        Assert.Equal("Coding", ended.GetProperty("taskTypeAtScoring").GetString());
        Assert.Equal("Sửa lỗi", ended.GetProperty("workItemTitleAtScoring").GetString());
        Assert.Equal("Dự án A", ended.GetProperty("projectNameAtScoring").GetString());
        Assert.False(ended.GetProperty("dailyCapApplied").GetBoolean());
        Assert.True(ended.GetProperty("growthDelta").GetDouble() > 0);
        await AssertReadsAsync(client, ended);

        using var update = await client.PutAsJsonAsync($"/work-items/{item}", new
        {
            title = "Thiết kế", type = "Design", complexity = "S", contextVersion = version,
            devContext = new { projectName = "Dự án B" }
        });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        using var retry = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason = "Cancelled" });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var retried = await retry.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Completed", retried.GetProperty("status").GetString());
        AssertStoredFields(ended, retried);
        await AssertReadsAsync(client, ended);
        var november = await client.GetFromJsonAsync<JsonElement>("/tree/months/2026-11");
        Assert.Empty(november.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task ReopeningKeepsOldPlacement()
    {
        using var client = fixture.Factory.CreateClient();
        var (owner, item, _) = await CreateItemAsync(client);
        var ended = await CloseAsync(owner, item, MidnightEnd, SessionStatus.Completed);
        var id = ended.GetProperty("sessionId").GetGuid();
        Assert.Equal("pending", ended.GetProperty("placement").GetString());
        foreach (var status in new[] { "Done", "Open" })
        {
            using var change = await client.PatchAsJsonAsync($"/work-items/{item}/status", new { status });
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
            using var retry = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason = "Completed" });
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            var after = await retry.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("branch", after.GetProperty("placement").GetString());
            Assert.Equal(ended.GetProperty("growthDelta").GetDouble(), after.GetProperty("growthDelta").GetDouble());
            await AssertReadsAsync(client, after);
        }
        var next = await CloseAsync(owner, item, MidnightEnd.AddHours(1), SessionStatus.Completed);
        Assert.Equal("pending", next.GetProperty("placement").GetString());
        await AssertReadsAsync(client, next);
    }

    [Fact]
    public async Task CapRequiresEvidence()
    {
        using var client = fixture.Factory.CreateClient();
        var (owner, item, _) = await CreateItemAsync(client);
        var day = new DateOnly(2026, 12, 1);
        var legacy = new Session
        {
            UserId = owner, WorkItemId = item, Status = SessionStatus.Completed,
            StartedAtServer = MidnightEnd, EndedAtServer = MidnightEnd.AddHours(8),
            PlannedSeconds = 28800, GrossSeconds = 28800, EffectiveSeconds = 28800, CreditedSeconds = 28800,
            ScoringStatus = ScoringStatus.Scored, ScoringLocalDate = day, TreeIsValid = true,
            TreeTaskType = TaskType.Coding, TreeBranchAttached = false
        };
        var unscored = new Session
        {
            UserId = owner, WorkItemId = item, Status = SessionStatus.Completed,
            StartedAtServer = MidnightEnd.AddDays(-1), EndedAtServer = MidnightEnd.AddDays(-1).AddMinutes(10),
            PlannedSeconds = 600, GrossSeconds = 600
        };
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            db.Sessions.AddRange(legacy, unscored);
            await db.SaveChangesAsync();
        }
        var capped = await CloseAsync(owner, item, MidnightEnd.AddHours(9), SessionStatus.Completed);
        Assert.Equal("valid", capped.GetProperty("treeStatus").GetString());
        Assert.True(capped.GetProperty("effectiveSeconds").GetInt32() > 0);
        Assert.Equal(0, capped.GetProperty("creditedSeconds").GetInt32());
        Assert.True(capped.GetProperty("dailyCapApplied").GetBoolean());
        await AssertReadsAsync(client, capped);

        var cancelled = await CloseAsync(owner, item, MidnightEnd.AddHours(10), SessionStatus.Cancelled);
        Assert.Equal("cancelled", cancelled.GetProperty("treeStatus").GetString());
        Assert.Equal(0, cancelled.GetProperty("creditedSeconds").GetInt32());
        Assert.False(cancelled.GetProperty("dailyCapApplied").GetBoolean());
        await AssertReadsAsync(client, cancelled);

        var unknown = await client.GetFromJsonAsync<JsonElement>($"/sessions/{unscored.Id}");
        Assert.Equal("unknown", unknown.GetProperty("treeStatus").GetString());
        Assert.Equal("unknown", unknown.GetProperty("placement").GetString());
        foreach (var key in new[] { "dailyCapApplied", "scoringLocalDate", "projectNameAtScoring",
            "taskTypeAtScoring", "workItemTitleAtScoring" })
            Assert.Equal(JsonValueKind.Null, unknown.GetProperty(key).ValueKind);

        var historical = await client.GetFromJsonAsync<JsonElement>($"/sessions/{legacy.Id}");
        Assert.Equal(JsonValueKind.Null, historical.GetProperty("dailyCapApplied").ValueKind);
        Assert.Equal(JsonValueKind.Null, historical.GetProperty("projectNameAtScoring").ValueKind);
        await AssertReadsAsync(client, historical);
    }

    private static void AssertStoredFields(JsonElement expected, JsonElement actual)
    {
        foreach (var key in new[] { "scoringLocalDate", "treeStatus", "placement", "taskTypeAtScoring",
            "workItemTitleAtScoring", "projectNameAtScoring", "dailyCapApplied", "growthDelta", "creditedSeconds" })
            Assert.Equal(expected.GetProperty(key).ToString(), actual.GetProperty(key).ToString());
    }

    private static async Task AssertReadsAsync(HttpClient client, JsonElement ended)
    {
        var id = ended.GetProperty("sessionId").GetGuid();
        var detail = await client.GetFromJsonAsync<JsonElement>($"/sessions/{id}");
        AssertStoredFields(ended, detail);
        var tree = await client.GetFromJsonAsync<JsonElement>("/tree/months/2026-12");
        var leaf = tree.GetProperty("items").EnumerateArray().SelectMany(i => i.GetProperty("sessions").EnumerateArray())
            .Single(s => s.GetProperty("id").GetGuid() == id);
        Assert.Equal(ended.GetProperty("serverStartTime").GetDateTimeOffset(), leaf.GetProperty("serverStartTime").GetDateTimeOffset());
        Assert.Equal(ended.GetProperty("scoringLocalDate").GetString(), leaf.GetProperty("localDate").GetString());
        Assert.Equal(ended.GetProperty("treeStatus").GetString(), leaf.GetProperty("status").GetString());
        Assert.Equal(ended.GetProperty("taskTypeAtScoring").GetString(), leaf.GetProperty("taskType").GetString());
        foreach (var key in new[] { "placement", "workItemTitleAtScoring", "projectNameAtScoring",
            "dailyCapApplied", "growthDelta", "creditedSeconds" })
            Assert.Equal(ended.GetProperty(key).ToString(), leaf.GetProperty(key).ToString());
    }

    private async Task<JsonElement> CloseAsync(Guid owner, Guid item, DateTimeOffset end, SessionStatus status)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var row = new Session { UserId = owner, WorkItemId = item, StartedAtServer = end.AddMinutes(-10), PlannedSeconds = 900 };
        db.Sessions.Add(row);
        for (int i = 1; i <= 19; i++)
            db.ActivityEvents.Add(new ActivityEvent { SessionId = row.Id, Type = EventType.Heartbeat, Source = EventSource.Device,
                ClientEventId = Guid.NewGuid(), ClientTs = row.StartedAtServer.AddSeconds(i * 30), ServerTs = end });
        await db.SaveChangesAsync();
        var service = new SessionApplicationService(new SessionStore(db), new FixedClock(end));
        var result = await service.EndSessionAsync(owner, row.Id, status, default);
        Assert.Equal(Application.SessionModule.Contracts.EndSessionOutcome.Ended, result.Outcome);
        return JsonSerializer.SerializeToElement(result.Detail!, JsonSerializerOptions.Web);
    }

    private static async Task<(Guid Owner, Guid Item, int Version)> CreateItemAsync(HttpClient client)
    {
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        const string password = "Test-Password-123456";
        using var registration = await client.PostAsJsonAsync("/auth/register", new { email, password, displayName = "Snapshot" });
        registration.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password });
        var token = await login.Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        var owner = (await client.GetFromJsonAsync<JsonElement>("/auth/me")).GetProperty("id").GetGuid();
        using var creation = await client.PostAsJsonAsync("/work-items", new
        {
            title = "Sửa lỗi", type = "Coding", complexity = "S", devContext = new { projectName = "Dự án A" }
        });
        Assert.Equal(HttpStatusCode.Created, creation.StatusCode);
        var item = await creation.Content.ReadFromJsonAsync<JsonElement>();
        return (owner, item.GetProperty("id").GetGuid(), item.GetProperty("contextVersion").GetInt32());
    }

    private sealed class FixedClock(DateTimeOffset value) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => value;
    }
}
