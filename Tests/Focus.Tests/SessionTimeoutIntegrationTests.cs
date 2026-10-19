using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using Domain.Entities.SessionModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Infrastructure.SessionModule.BackgroundServices;
using Infrastructure.SessionModule.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class SessionTimeoutIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Password = "Test-Password-123456";
    private const int PlannedSeconds = 900;
    // D4: mốc chính sách = StartedAtServer + PlannedSeconds + 7200 giây.
    private static readonly DateTimeOffset Baseline = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PolicyEnd = Baseline.AddSeconds(PlannedSeconds + 7200);

    [Fact]
    public void Fixture_does_not_host_session_timeout_worker()
    {
        var hosted = fixture.Factory.Services.GetServices<IHostedService>();
        Assert.DoesNotContain(hosted, service => service is SessionTimeoutWorker);
    }

    [Fact]
    public async Task Scan_closes_only_sessions_past_policy_instant_with_policy_timestamp()
    {
        using var client = await AuthenticatedClientAsync();
        var (sessionId, _) = await StartExpiredCandidateAsync(client);

        // Trước và đúng mốc (now > mốc là điều kiện): chưa đóng.
        Assert.Equal(0, await ScanAsync(PolicyEnd.AddSeconds(-1)));
        Assert.Equal(0, await ScanAsync(PolicyEnd));
        Assert.Equal(SessionStatus.Active, await StatusAsync(sessionId));

        // Sau mốc: đóng Cancelled với timestamp/GrossSeconds theo đúng mốc chính sách,
        // không theo lúc worker tỉnh lại.
        Assert.Equal(1, await ScanAsync(PolicyEnd.AddSeconds(1)));
        var row = await RowAsync(sessionId);
        Assert.Equal(SessionStatus.Cancelled, row.Status);
        Assert.Equal(PolicyEnd, row.EndedAtServer);
        Assert.Equal(PlannedSeconds + 7200, row.GrossSeconds);

        // Chạy lặp: lượt sau không đóng lại/không đổi kết quả.
        Assert.Equal(0, await ScanAsync(PolicyEnd.AddDays(1)));
        Assert.Equal(PolicyEnd, (await RowAsync(sessionId)).EndedAtServer);
    }

    [Fact]
    public async Task Scan_does_not_touch_sessions_already_closed()
    {
        using var client = await AuthenticatedClientAsync();
        var (sessionId, owner) = await StartExpiredCandidateAsync(client);
        var manualEnd = PolicyEnd.AddHours(-1);

        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var service = new SessionApplicationService(new SessionStore(db), new FixedClock(manualEnd));
            var (outcome, detail) = await service.EndSessionAsync(
                owner, sessionId, SessionStatus.Completed, default);
            Assert.Equal(EndSessionOutcome.Ended, outcome);
            Assert.NotNull(detail);
        }

        Assert.Equal(0, await ScanAsync(PolicyEnd.AddSeconds(1)));
        var row = await RowAsync(sessionId);
        Assert.Equal(SessionStatus.Completed, row.Status);
        Assert.Equal(manualEnd, row.EndedAtServer);
    }

    [Fact]
    public async Task Two_scans_on_same_session_close_it_once()
    {
        using var client = await AuthenticatedClientAsync();
        var (sessionId, _) = await StartExpiredCandidateAsync(client);
        var scanAt = PolicyEnd.AddSeconds(5);

        var counts = await Task.WhenAll(
            ScanWithNewScopeAsync(scanAt),
            ScanWithNewScopeAsync(scanAt));

        Assert.Equal(1, counts.Sum());
        var row = await RowAsync(sessionId);
        Assert.Equal(SessionStatus.Cancelled, row.Status);
        Assert.Equal(PolicyEnd, row.EndedAtServer);
    }

    [Fact]
    public async Task Scan_and_manual_end_on_same_session_never_overwrite()
    {
        using var client = await AuthenticatedClientAsync();
        var (sessionId, owner) = await StartExpiredCandidateAsync(client);
        var scanAt = PolicyEnd.AddSeconds(5);
        var manualEnd = PolicyEnd.AddHours(1);

        var scanTask = ScanWithNewScopeAsync(scanAt);
        var endTask = Task.Run(async () =>
        {
            using var scope = fixture.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var service = new SessionApplicationService(new SessionStore(db), new FixedClock(manualEnd));
            return await service.EndSessionAsync(owner, sessionId, SessionStatus.Completed, default);
        });

        var scanCount = await scanTask;
        var (outcome, detail) = await endTask;
        var row = await RowAsync(sessionId);

        // Đúng một trong hai chốt session; bên thua trả bản đã lưu, không ghi đè.
        if (outcome == EndSessionOutcome.Ended)
        {
            Assert.Equal(0, scanCount);
            Assert.Equal(SessionStatus.Completed, row.Status);
            Assert.Equal(manualEnd, row.EndedAtServer);
            Assert.Equal("Completed", detail!.Status);
        }
        else
        {
            Assert.Equal(EndSessionOutcome.AlreadyClosed, outcome);
            Assert.Equal(1, scanCount);
            Assert.Equal(SessionStatus.Cancelled, row.Status);
            Assert.Equal(PolicyEnd, row.EndedAtServer);
            Assert.Equal("Cancelled", detail!.Status);
        }
    }

    [Fact]
    public async Task Scan_processes_at_most_batch_size_per_run()
    {
        using var first = await AuthenticatedClientAsync();
        using var second = await AuthenticatedClientAsync();
        var (sessionA, _) = await StartExpiredCandidateAsync(first);
        var (sessionB, _) = await StartExpiredCandidateAsync(second);
        var scanAt = PolicyEnd.AddSeconds(5);

        // batchSize = 1: mỗi lượt chỉ đóng một phiên Active quá hạn.
        Assert.Equal(1, await CloseWithNewScopeAsync(scanAt, batchSize: 1));
        Assert.Equal(1, await CloseWithNewScopeAsync(scanAt, batchSize: 1));
        Assert.Equal(SessionStatus.Cancelled, await StatusAsync(sessionA));
        Assert.Equal(SessionStatus.Cancelled, await StatusAsync(sessionB));
    }

    [Fact]
    public async Task Scan_recovers_after_a_database_error()
    {
        using var client = await AuthenticatedClientAsync();
        var (sessionId, _) = await StartExpiredCandidateAsync(client);
        var scanAt = PolicyEnd.AddSeconds(5);

        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE OR REPLACE FUNCTION abort_timeout_scan() RETURNS trigger AS $$
                BEGIN RAISE EXCEPTION 'timeout-scan-fault'; END; $$ LANGUAGE plpgsql;
                CREATE TRIGGER trg_abort_timeout_scan
                BEFORE UPDATE ON sessions FOR EACH ROW EXECUTE FUNCTION abort_timeout_scan();
                """);
        }

        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => ScanWithNewScopeAsync(scanAt));
            Assert.Equal(SessionStatus.Active, await StatusAsync(sessionId));
        }
        finally
        {
            using var scope = fixture.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS trg_abort_timeout_scan ON sessions;
                DROP FUNCTION IF EXISTS abort_timeout_scan();
                """);
        }

        // DB phục hồi: vòng sau đóng được phiên.
        Assert.Equal(1, await ScanWithNewScopeAsync(scanAt));
        Assert.Equal(SessionStatus.Cancelled, await StatusAsync(sessionId));
    }

    private async Task<int> ScanAsync(DateTimeOffset now) => await ScanWithNewScopeAsync(now);

    private async Task<int> ScanWithNewScopeAsync(DateTimeOffset now)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var scanner = new SessionTimeoutService(new SessionStore(db), new FixedClock(now));
        return await scanner.ScanOnceAsync(default);
    }

    private async Task<int> CloseWithNewScopeAsync(DateTimeOffset now, int batchSize)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        return await new SessionStore(db).CloseExpiredActiveSessionsAsync(now, batchSize, default);
    }

    private async Task<Session> RowAsync(Guid sessionId)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        return await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
    }

    private async Task<SessionStatus> StatusAsync(Guid sessionId) => (await RowAsync(sessionId)).Status;

    private async Task<(Guid SessionId, Guid OwnerId)> StartExpiredCandidateAsync(HttpClient client)
    {
        var item = await CreateIdAsync(client, "Timeout candidate");
        using var started = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = item, plannedSeconds = PlannedSeconds });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var sessionId = (await started.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("sessionId").GetGuid();

        // Đặt StartedAtServer xác định để kiểm tra biên mốc chính sách.
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE sessions SET started_at_server = {0} WHERE id = {1}", Baseline, sessionId);
        var owner = await db.Sessions.AsNoTracking()
            .Where(x => x.Id == sessionId).Select(x => x.UserId).SingleAsync();
        return (sessionId, owner);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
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
            new { email, password = Password, displayName = "Timeouter" })) { }
        var pair = await (await client.PostAsJsonAsync("/auth/login",
            new { email, password = Password }))
            .Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        return client;
    }
}
