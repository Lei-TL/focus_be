using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.UserModule.Contracts;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class MonthlyTreeIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Snapshot_reports_credit_overflow_without_losing_session_data()
    {
        using var client = await LoginAsync();
        using var created = await client.PostAsJsonAsync("/work-items", new { title = "Large credits", type = "Coding", complexity = "S" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            using var started = await client.PostAsJsonAsync("/sessions/start", new { workItemId = item });
            Assert.Equal(HttpStatusCode.Created, started.StatusCode);
            var id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
            ids.Add(id);
            using var end = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason = "Completed" });
            Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        }
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var sessions = await db.Sessions.Where(s => ids.Contains(s.Id)).ToListAsync();
        var month = sessions[0].ScoringLocalDate!.Value.ToString("yyyy-MM");
        foreach (var session in sessions.Take(2)) session.GrowthDelta = double.MaxValue / 2;
        await db.SaveChangesAsync();
        var finite = await SnapshotAsync(client, month);
        Assert.False(finite.GetProperty("creditOverflow").GetBoolean());
        Assert.True(double.IsFinite(finite.GetProperty("totalCredit").GetDouble()));
        sessions[2].GrowthDelta = double.MaxValue / 2;
        await db.SaveChangesAsync();

        var snapshot = await SnapshotAsync(client, month);
        Assert.True(snapshot.GetProperty("creditOverflow").GetBoolean());
        Assert.True(snapshot.GetProperty("partial").GetBoolean());
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("totalCredit").ValueKind);
        Assert.Equal(3, snapshot.GetProperty("items")[0].GetProperty("sessions").GetArrayLength());
    }

    [Fact]
    public async Task Legacy_writers_cannot_close_sessions_or_change_tree_relevant_work_item_fields()
    {
        using var client = await LoginAsync();
        using var created = await client.PostAsJsonAsync("/work-items", new { title = "Mixed writers", type = "Coding", complexity = "S" });
        var item = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        // A session started while the pre-guard version was live must still be
        // closable by the new writer after migration, but not by an old writer.
        using var started = await client.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        var sessionId = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        await db.Database.MigrateAsync("20261126164113_MonthlyTree");
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync(); // restart / repeated migration is safe

        await using (var oldSessionTx = await db.Database.BeginTransactionAsync())
        {
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                db.Database.ExecuteSqlInterpolatedAsync($"UPDATE sessions SET status = 1 WHERE id = {sessionId}"));
            Assert.Equal("P0001", error.SqlState);
            await oldSessionTx.RollbackAsync();
        }
        await using (var oldWorkItemTx = await db.Database.BeginTransactionAsync())
        {
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                db.Database.ExecuteSqlInterpolatedAsync($"UPDATE work_items SET status = 1 WHERE id = {item}"));
            Assert.Equal("P0001", error.SqlState);
            await oldWorkItemTx.RollbackAsync();
        }
        await using (var oldWorkItemTx = await db.Database.BeginTransactionAsync())
        {
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                db.Database.ExecuteSqlInterpolatedAsync($"UPDATE work_items SET title = {'x'} WHERE id = {item}"));
            Assert.Equal("P0001", error.SqlState);
            await oldWorkItemTx.RollbackAsync();
        }
        await using (var oldWorkItemTx = await db.Database.BeginTransactionAsync())
        {
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                db.Database.ExecuteSqlInterpolatedAsync($"UPDATE work_items SET type = 1 WHERE id = {item}"));
            Assert.Equal("P0001", error.SqlState);
            await oldWorkItemTx.RollbackAsync();
        }
        // Unrelated fields are not part of the compatibility boundary.
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE work_items SET description = {'x'} WHERE id = {item}");

        using var end = await client.PostAsJsonAsync($"/sessions/{sessionId}/end", new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        using var close = await client.PatchAsJsonAsync($"/work-items/{item}/status", new { status = "Done" });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        using var reopen = await client.PatchAsJsonAsync($"/work-items/{item}/status", new { status = "Open" });
        Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
        using var update = await client.PutAsJsonAsync($"/work-items/{item}", new { title = "Changed", type = "Design", complexity = "S" });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
    }

    [Fact]
    public async Task Empty_month_identity_is_persisted_once_and_remains_stable_after_seed_changes()
    {
        using var client = await LoginAsync();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var ownerId = (await client.GetFromJsonAsync<JsonElement>("/auth/me")).GetProperty("id").GetGuid();
        var owner = await db.Users.SingleAsync(u => u.Id == ownerId);
        owner.Seed = 123456789;
        await db.SaveChangesAsync();

        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(owner.TimeZoneId));
        var currentMonth = new DateOnly(localNow.Year, localNow.Month, 1);
        var monthText = currentMonth.ToString("yyyy-MM");
        var both = await Task.WhenAll(SnapshotAsync(client, monthText), SnapshotAsync(client, monthText));
        Assert.All(both, snapshot =>
        {
            Assert.Equal("123456789", snapshot.GetProperty("seed").GetString());
            Assert.Equal(1, snapshot.GetProperty("rulesVersion").GetInt32());
            Assert.True(snapshot.GetProperty("materialized").GetBoolean());
        });
        Assert.Equal(both[0].GetProperty("revision").GetString(), both[1].GetProperty("revision").GetString());
        Assert.Equal(1, await db.MonthlyTrees.CountAsync(t => t.UserId == ownerId && t.Month == currentMonth));
        owner.Seed = 987654321;
        await db.SaveChangesAsync();
        var again = await SnapshotAsync(client, monthText);
        Assert.Equal("123456789", again.GetProperty("seed").GetString());
        Assert.Equal(1, again.GetProperty("rulesVersion").GetInt32());
        Assert.NotEqual(both[0].GetProperty("revision").GetString(), again.GetProperty("revision").GetString());
    }

    [Fact]
    public async Task Snapshot_is_owned_lossless_and_tracks_close_and_reopen_without_duplicate_leaves()
    {
        using var a = await LoginAsync();
        using var b = await LoginAsync();
        using var create = await a.PostAsJsonAsync("/work-items", new { title = "Tree item", type = "Coding", complexity = "S" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var item = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var ownerId = await db.WorkItems.Where(x => x.Id == item).Select(x => x.UserId).SingleAsync();
        var owner = await db.Users.SingleAsync(x => x.Id == ownerId);
        owner.Seed = long.MinValue;
        await db.SaveChangesAsync();
        using var started = await a.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        using var end = await a.PostAsJsonAsync($"/sessions/{id}/end", new { reason = "Cancelled" });
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        db.ChangeTracker.Clear();
        var session = await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == id);
        var month = session.ScoringLocalDate!.Value.ToString("yyyy-MM");
        var pending = await SnapshotAsync(a, month);
        Assert.Equal(long.MinValue.ToString(), pending.GetProperty("seed").GetString());
        Assert.Equal("cancelled", Leaf(pending).GetProperty("status").GetString());
        Assert.True(Leaf(pending).GetProperty("grossSeconds").GetInt32() >= 0);
        Assert.Equal("pending", Leaf(pending).GetProperty("placement").GetString());
        var foreign = await SnapshotAsync(b, month);
        Assert.Empty(foreign.GetProperty("items").EnumerateArray());
        using var close = await a.PatchAsJsonAsync($"/work-items/{item}/status", new { status = "Done" });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        var closed = await SnapshotAsync(a, month);
        Assert.Equal("branch", Leaf(closed).GetProperty("placement").GetString());
        Assert.NotEqual(pending.GetProperty("revision").GetString(), closed.GetProperty("revision").GetString());
        using var closeAgain = await a.PatchAsJsonAsync($"/work-items/{item}/status", new { status = "Done" });
        Assert.Equal(HttpStatusCode.OK, closeAgain.StatusCode);
        var retried = await SnapshotAsync(a, month);
        Assert.Equal(closed.GetProperty("revision").GetString(), retried.GetProperty("revision").GetString());
        using var reopen = await a.PatchAsJsonAsync($"/work-items/{item}/status", new { status = "Open" });
        Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
        var reopened = await SnapshotAsync(a, month);
        Assert.Equal("branch", Leaf(reopened).GetProperty("placement").GetString());
        Assert.Single(reopened.GetProperty("items")[0].GetProperty("sessions").EnumerateArray());
        using var restarted = await a.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        Assert.Equal(HttpStatusCode.Created, restarted.StatusCode);
        var next = (await restarted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        using var endAgain = await a.PostAsJsonAsync($"/sessions/{next}/end", new { reason = "Cancelled" });
        Assert.Equal(HttpStatusCode.OK, endAgain.StatusCode);
        var newPending = await SnapshotAsync(a, month);
        var leaves = newPending.GetProperty("items")[0].GetProperty("sessions").EnumerateArray().ToArray();
        Assert.Equal(2, leaves.Length);
        Assert.Equal("branch", leaves.Single(l => l.GetProperty("id").GetGuid() == id).GetProperty("placement").GetString());
        Assert.Equal("pending", leaves.Single(l => l.GetProperty("id").GetGuid() == next).GetProperty("placement").GetString());
        using var reclose = await a.PatchAsJsonAsync($"/work-items/{item}/status", new { status = "Done" });
        Assert.Equal(HttpStatusCode.OK, reclose.StatusCode);
        var final = await SnapshotAsync(a, month);
        Assert.All(final.GetProperty("items")[0].GetProperty("sessions").EnumerateArray(),
            l => Assert.Equal("branch", l.GetProperty("placement").GetString()));
    }

    [Fact]
    public async Task Snapshot_rejects_invalid_month_and_requires_authentication()
    {
        using var anonymous = fixture.Factory.CreateClient();
        using var denied = await anonymous.GetAsync("/tree/months/2026-11");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var client = await LoginAsync();
        using var invalid = await client.GetAsync("/tree/months/2026-13");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Historical_unknown_evidence_is_not_guessed_or_assigned_to_a_month()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Unknown", type = "Coding", complexity = "S" });
        var item = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var started = await client.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        using var end = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var old = await db.Sessions.SingleAsync(s => s.Id == id);
        var month = old.ScoringLocalDate!.Value.ToString("yyyy-MM");
        old.TreeIsValid = null;
        old.TreeTaskType = null;
        old.TreeBranchAttached = null;
        await db.SaveChangesAsync();
        var knownDay = await SnapshotAsync(client, month);
        Assert.True(knownDay.GetProperty("partial").GetBoolean());
        Assert.True(knownDay.GetProperty("streakIncomplete").GetBoolean());
        Assert.Equal(JsonValueKind.Null, knownDay.GetProperty("streak").ValueKind);
        Assert.Equal("unknown", Leaf(knownDay).GetProperty("status").GetString());
        Assert.Equal("unknown", Leaf(knownDay).GetProperty("placement").GetString());
        Assert.Equal(JsonValueKind.Null, Leaf(knownDay).GetProperty("taskType").ValueKind);
        old.ScoringLocalDate = null;
        await db.SaveChangesAsync();
        var unknownDay = await SnapshotAsync(client, month);
        Assert.True(unknownDay.GetProperty("partial").GetBoolean());
        Assert.Equal(1, unknownDay.GetProperty("unknownMonthCount").GetInt32());
        Assert.Empty(unknownDay.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Closed_scored_session_captures_validity_and_type_at_scoring_time()
    {
        using var client = await LoginAsync();
        using var created = await client.PostAsJsonAsync("/work-items", new { title = "Evidence", type = "Coding", complexity = "S" });
        var item = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var started = await client.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        var start = DateTimeOffset.UtcNow.AddMinutes(-6);
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var session = await db.Sessions.SingleAsync(s => s.Id == id);
        session.StartedAtServer = start;
        await db.SaveChangesAsync();
        using var events = await client.PostAsJsonAsync($"/sessions/{id}/events", new { events = new[] {
            new { clientEventId = Guid.NewGuid(), type = "Heartbeat", source = "Device", clientTs = start.AddMinutes(3) }
        }});
        Assert.Equal(HttpStatusCode.OK, events.StatusCode);
        using var ended = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
        db.ChangeTracker.Clear();
        var saved = await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == id);
        Assert.True(saved.TreeIsValid);
        Assert.Equal(Domain.Enums.TaskType.Coding, saved.TreeTaskType);
        Assert.False(saved.TreeBranchAttached);
        using var update = await client.PutAsJsonAsync($"/work-items/{item}", new { title = "Evidence", type = "Design", complexity = "S" });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var snapshot = await SnapshotAsync(client, saved.ScoringLocalDate!.Value.ToString("yyyy-MM"));
        Assert.Equal("valid", Leaf(snapshot).GetProperty("status").GetString());
        Assert.Equal("Coding", Leaf(snapshot).GetProperty("taskType").GetString());
    }

    [Fact]
    public async Task Upgrade_from_m4_keeps_scored_evidence_unknown_without_guessing()
    {
        using var client = await LoginAsync();
        using var created = await client.PostAsJsonAsync("/work-items", new { title = "Old scored", type = "Coding", complexity = "S" });
        var item = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var started = await client.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        using var end = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        await db.Database.MigrateAsync("20261126032155_M4_Scoring");
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();
        var saved = await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == id);
        Assert.Equal(Domain.Enums.ScoringStatus.Scored, saved.ScoringStatus);
        Assert.Null(saved.TreeIsValid);
        Assert.Null(saved.TreeTaskType);
        Assert.Null(saved.TreeBranchAttached);
        Assert.NotNull(saved.ScoringLocalDate);
        Assert.False(db.Database.HasPendingModelChanges());
        var snapshot = await SnapshotAsync(client, saved.ScoringLocalDate!.Value.ToString("yyyy-MM"));
        Assert.True(snapshot.GetProperty("partial").GetBoolean());
        Assert.Equal("unknown", Leaf(snapshot).GetProperty("status").GetString());
    }

    private static JsonElement Leaf(JsonElement value) => value.GetProperty("items")[0].GetProperty("sessions")[0];

    private static async Task<JsonElement> SnapshotAsync(HttpClient client, string month)
    {
        using var response = await client.GetAsync($"/tree/months/{month}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpClient> LoginAsync()
    {
        const string password = "Test-Password-123456";
        var client = fixture.Factory.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        using (var register = await client.PostAsJsonAsync("/auth/register", new { email, password, displayName = "Tree test" }))
            Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var pair = await login.Content.ReadFromJsonAsync<TokenPair>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        return client;
    }
}
