using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class SessionEventsIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Password = "Test-Password-123456";

    [Fact]
    public async Task Batch_records_counts_and_server_timestamps()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);
        var now = DateTimeOffset.UtcNow;

        using var response = await client.PostAsJsonAsync($"/sessions/{session}/events", new
        {
            events = new[]
            {
                new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = now },
                new { clientEventId = Guid.CreateVersion7(), type = "Foreground", source = "VsCode", clientTs = now.AddSeconds(-60) },
                new { clientEventId = Guid.CreateVersion7(), type = "Background", source = "Device", clientTs = now.AddSeconds(-299) }
            }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, body.GetProperty("receivedCount").GetInt32());
        Assert.Equal(3, body.GetProperty("insertedCount").GetInt32());
        Assert.Equal(0, body.GetProperty("duplicateCount").GetInt32());

        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var rows = await db.ActivityEvents.AsNoTracking()
            .Where(x => x.SessionId == session).OrderBy(x => x.ServerTs).ToListAsync();
        Assert.Equal(3, rows.Count);
        // ServerTs do server đặt (xấp xỉ now), không lấy từ client.
        Assert.All(rows, r => Assert.True((now - r.ServerTs).Duration() < TimeSpan.FromMinutes(1)));
        Assert.All(rows, r => Assert.False(r.IsSuspicious));
    }

    [Fact]
    public async Task Suspicious_flags_beyond_300_seconds()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);
        var now = DateTimeOffset.UtcNow;
        // Margin 5 giây trừ latency request: biên tuyệt đối 300 khóa bằng unit test clock cố định.
        var fresh = Guid.CreateVersion7();
        var stale = Guid.CreateVersion7();
        var future = Guid.CreateVersion7();

        using var response = await client.PostAsJsonAsync($"/sessions/{session}/events", new
        {
            events = new[]
            {
                new { clientEventId = fresh, type = "Heartbeat", source = "Device", clientTs = now.AddSeconds(-295) },
                new { clientEventId = stale, type = "Heartbeat", source = "Device", clientTs = now.AddSeconds(-305) },
                new { clientEventId = future, type = "Heartbeat", source = "Device", clientTs = now.AddSeconds(305) }
            }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var flags = await db.ActivityEvents.AsNoTracking().Where(x => x.SessionId == session)
            .ToDictionaryAsync(x => x.ClientEventId, x => x.IsSuspicious);
        Assert.False(flags[fresh]);
        Assert.True(flags[stale]);
        Assert.True(flags[future]);
    }

    [Fact]
    public async Task Client_ts_with_non_utc_offset_is_accepted_and_stored_in_utc()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);
        // Client thật (Asia/Ho_Chi_Minh) gửi giờ địa phương kèm offset, không gửi Z.
        // Mốc lấy từ đồng hồ nên assertion không hỏng theo ngày tháng.
        var clientEventId = Guid.CreateVersion7();
        // PostgreSQL timestamptz chỉ giữ microsecond: làm tròn xuống để so khớp instant chính xác.
        var nowUtc = DateTimeOffset.UtcNow;
        var clientTs = new DateTimeOffset(nowUtc.Ticks - nowUtc.Ticks % 10, TimeSpan.Zero)
            .ToOffset(TimeSpan.FromHours(7));
        var payload = new
        {
            events = new[]
            {
                new { clientEventId, type = "Heartbeat", source = "Device", clientTs }
            }
        };
        var json = JsonSerializer.Serialize(payload);
        // Chứng minh đúng lớp lỗi này trên wire: offset +07:00, không phải UTC.
        Assert.Contains("+07:00", json);

        using (var response = await client.PostAsync($"/sessions/{session}/events",
            new StringContent(json, Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, body.GetProperty("receivedCount").GetInt32());
            Assert.Equal(1, body.GetProperty("insertedCount").GetInt32());
            Assert.Equal(0, body.GetProperty("duplicateCount").GetInt32());
        }

        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var stored = await db.ActivityEvents.AsNoTracking()
            .SingleAsync(x => x.ClientEventId == clientEventId);
        // Cùng một thời điểm tuyệt đối (10:12:23.695+07:00 == 03:12:23.695Z), chỉ khác biểu diễn.
        Assert.Equal(clientTs.ToUniversalTime(), stored.ClientTs);
        Assert.Equal(TimeSpan.Zero, stored.ClientTs.Offset);
        // IsSuspicious tính bằng số học DateTimeOffset nên offset lạ không đổi kết quả.
        Assert.False(stored.IsSuspicious);

        // Dedupe (session_id, client_event_id) vẫn giữ khi client retry bằng cùng id.
        using var retry = await client.PostAsync($"/sessions/{session}/events",
            new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var retryBody = await retry.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, retryBody.GetProperty("receivedCount").GetInt32());
        Assert.Equal(0, retryBody.GetProperty("insertedCount").GetInt32());
        Assert.Equal(1, retryBody.GetProperty("duplicateCount").GetInt32());
        Assert.Equal(1, await db.ActivityEvents.CountAsync(x => x.ClientEventId == clientEventId));
    }

    [Fact]
    public async Task Retry_keeps_first_payload_and_counts_duplicates()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);
        var id = Guid.CreateVersion7();
        var firstTs = DateTimeOffset.UtcNow.AddMinutes(-10);

        using (var first = await client.PostAsJsonAsync($"/sessions/{session}/events", new
        {
            events = new[] { new { clientEventId = id, type = "Foreground", source = "VsCode", clientTs = firstTs } }
        }))
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var retry = await client.PostAsJsonAsync($"/sessions/{session}/events", new
        {
            events = new[]
            {
                new { clientEventId = id, type = "Killed", source = "Device", clientTs = DateTimeOffset.UtcNow },
                new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow }
            }
        });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var body = await retry.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, body.GetProperty("receivedCount").GetInt32());
        Assert.Equal(1, body.GetProperty("insertedCount").GetInt32());
        Assert.Equal(1, body.GetProperty("duplicateCount").GetInt32());

        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var kept = await db.ActivityEvents.AsNoTracking().SingleAsync(x => x.ClientEventId == id);
        Assert.Equal(Domain.Enums.EventType.Foreground, kept.Type);
        Assert.Equal(Domain.Enums.EventSource.VsCode, kept.Source);
        Assert.Equal(2, await db.ActivityEvents.CountAsync(x => x.SessionId == session));
    }

    [Fact]
    public async Task Concurrent_duplicate_batches_store_single_row()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);
        var id = Guid.CreateVersion7();
        var payload = new
        {
            events = new[] { new { clientEventId = id, type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow } }
        };

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            client.PostAsJsonAsync($"/sessions/{session}/events", payload)));
        foreach (var r in results) using (r) Assert.Equal(HttpStatusCode.OK, r.StatusCode);

        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        Assert.Equal(1, await db.ActivityEvents.CountAsync(x => x.ClientEventId == id));
    }

    [Fact]
    public async Task Events_on_closed_session_return_409()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            await db.Sessions.Where(x => x.Id == session)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, Domain.Enums.SessionStatus.Completed));
        }

        using var response = await client.PostAsJsonAsync($"/sessions/{session}/events", new
        {
            events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow } }
        });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(InvalidBatches))]
    public async Task Invalid_batch_returns_400(string name, string json)
    {
        // Body sai nên validation fail trước handler: dùng session id ngẫu nhiên,
        // không cần tạo session thật, không ghi gì để kiểm tra.
        // Client dùng chung nên không dispose ở đây.
        var client = await SharedValidationClientAsync();
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"/sessions/{Guid.CreateVersion7()}/events", content);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, name);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("errors", out _), name);
    }

    [Fact]
    public async Task Mixed_valid_invalid_batch_writes_nothing()
    {
        using var client = await AuthenticatedClientAsync();
        var session = await StartAsync(client);
        using var content = new StringContent(
            """{"events":[{"clientEventId":"11111111-1111-1111-1111-111111111111","type":"Heartbeat","source":"Device","clientTs":"2026-09-22T00:00:00Z"},{"clientEventId":"22222222-2222-2222-2222-222222222222","type":"Bogus","source":"Device","clientTs":"2026-09-22T00:00:00Z"}]}""",
            Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"/sessions/{session}/events", content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        Assert.Equal(0, await db.ActivityEvents.CountAsync(x => x.SessionId == session));
    }

    public static TheoryData<string, string> InvalidBatches() => new()
    {
        { "null events", """{"events":null}""" },
        { "empty batch", """{"events":[]}""" },
        { "null element", """{"events":[null]}""" },
        { "bad type", """{"events":[{"clientEventId":"11111111-1111-1111-1111-111111111111","type":"Napping","source":"Device","clientTs":"2026-09-22T00:00:00Z"}]}""" },
        { "bad source", """{"events":[{"clientEventId":"11111111-1111-1111-1111-111111111111","type":"Heartbeat","source":"Phone","clientTs":"2026-09-22T00:00:00Z"}]}""" },
        { "empty guid", """{"events":[{"clientEventId":"00000000-0000-0000-0000-000000000000","type":"Heartbeat","source":"Device","clientTs":"2026-09-22T00:00:00Z"}]}""" },
        { "bad timestamp", """{"events":[{"clientEventId":"11111111-1111-1111-1111-111111111111","type":"Heartbeat","source":"Device","clientTs":"not-a-time"}]}""" }
    };

    [Fact]
    public async Task Batch_over_200_returns_400()
    {
        var client = await SharedValidationClientAsync();
        var sb = new StringBuilder("{\"events\":[");
        for (var i = 0; i < 201; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"clientEventId\":\"").Append(Guid.CreateVersion7().ToString("D"))
                .Append("\",\"type\":\"Heartbeat\",\"source\":\"Device\",\"clientTs\":\"2026-09-22T00:00:00Z\"}");
        }
        sb.Append("]}");
        using var content = new StringContent(sb.ToString(), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"/sessions/{Guid.CreateVersion7()}/events", content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Events_foreign_session_returns_404()
    {
        using var client = await AuthenticatedClientAsync();
        using var other = await AuthenticatedClientAsync();
        var foreign = await StartAsync(other);

        using var response = await client.PostAsJsonAsync($"/sessions/{foreign}/events", new
        {
            events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow } }
        });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Events_require_authentication()
    {
        using var client = fixture.Factory.CreateClient();
        using var response = await client.PostAsJsonAsync($"/sessions/{Guid.CreateVersion7()}/events", new
        {
            events = new[] { new { clientEventId = Guid.CreateVersion7(), type = "Heartbeat", source = "Device", clientTs = DateTimeOffset.UtcNow } }
        });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static async Task<Guid> StartAsync(HttpClient client)
    {
        using var item = await client.PostAsJsonAsync("/work-items",
            new { title = "Session work", type = "Coding", complexity = "S" });
        Assert.Equal(HttpStatusCode.Created, item.StatusCode);
        var itemId = (await item.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var response = await client.PostAsJsonAsync("/sessions/start", new { workItemId = itemId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
    }

    // Một user chung cho các case 400 (validation fail trước handler nên không tạo state).
    private static HttpClient? sharedValidationClient;
    private static readonly SemaphoreSlim SharedGate = new(1, 1);
    private async Task<HttpClient> SharedValidationClientAsync()
    {
        if (sharedValidationClient is not null) return sharedValidationClient;
        await SharedGate.WaitAsync();
        try { sharedValidationClient ??= await AuthenticatedClientAsync(); }
        finally { SharedGate.Release(); }
        return sharedValidationClient;
    }

    private async Task<HttpClient> AuthenticatedClientAsync()
    {
        var client = fixture.Factory.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        using (await client.PostAsJsonAsync("/auth/register",
            new { email, password = Password, displayName = "Emitter" })) { }
        var pair = await (await client.PostAsJsonAsync("/auth/login",
            new { email, password = Password }))
            .Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        return client;
    }
}
