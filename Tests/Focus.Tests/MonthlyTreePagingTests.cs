using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.UserModule.Contracts;
using Domain.Entities.SessionModule;
using Domain.Entities.MonthlyTreeModule;
using Domain.Entities.WorkItemModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class MonthlyTreePagingTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Pages_are_bounded_and_reject_a_cursor_after_relevant_data_changes()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Pages", type = "Coding", complexity = "S" });
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Guid firstSession = Guid.Empty;
        for (var i = 0; i < 2; i++)
        {
            using var start = await client.PostAsJsonAsync("/sessions/start", new { workItemId = itemId });
            var session = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
            if (i == 0) firstSession = session;
            using var end = await client.PostAsJsonAsync($"/sessions/{session}/end", new { reason = "Completed" });
            Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        }
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var firstDate = await db.Sessions.Where(s => s.Id == firstSession).Select(s => s.ScoringLocalDate).SingleAsync();
        var month = firstDate!.Value.ToString("yyyy-MM");
        using var first = await client.GetAsync($"/tree/months/{month}?pageSize=1");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var page = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(page.GetProperty("items")[0].GetProperty("sessions").EnumerateArray());
        Assert.Equal(2, page.GetProperty("totalSessions").GetInt32());
        Assert.True(page.GetProperty("materialized").GetBoolean());
        var cursor = page.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        using var second = await client.GetAsync($"/tree/months/{month}?pageSize=1&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var page2 = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(page2.GetProperty("items")[0].GetProperty("sessions").EnumerateArray());
        Assert.NotEqual(page.GetProperty("items")[0].GetProperty("sessions")[0].GetProperty("id").GetGuid(),
            page2.GetProperty("items")[0].GetProperty("sessions")[0].GetProperty("id").GetGuid());
        using var other = await LoginAsync();
        using var foreign = await other.GetAsync($"/tree/months/{month}?pageSize=1&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        using var newStart = await client.PostAsJsonAsync("/sessions/start", new { workItemId = itemId });
        var newId = (await newStart.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        using var newEnd = await client.PostAsJsonAsync($"/sessions/{newId}/end", new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, newEnd.StatusCode);
        using var staleAfterEnd = await client.GetAsync($"/tree/months/{month}?pageSize=1&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Equal(HttpStatusCode.Conflict, staleAfterEnd.StatusCode);
        using var refreshed = await client.GetAsync($"/tree/months/{month}?pageSize=1");
        var refreshedBody = await refreshed.Content.ReadFromJsonAsync<JsonElement>();
        var refreshedCursor = refreshedBody.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(refreshedCursor));
        using var update = await client.PutAsJsonAsync($"/work-items/{itemId}", new { title = "Changed", type = "Coding", complexity = "S" });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        using var stale = await client.GetAsync($"/tree/months/{month}?pageSize=1&cursor={Uri.EscapeDataString(refreshedCursor!)}");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task Concurrent_month_initialization_and_work_item_update_serialize_on_owner_without_deadlock()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Concurrent", type = "Coding", complexity = "S" });
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var owner = await db.WorkItems.Where(w => w.Id == itemId).Select(w => w.UserId).SingleAsync();
        var now = DateTimeOffset.UtcNow;
        db.Sessions.Add(new Session { UserId = owner, WorkItemId = itemId, StartedAtServer = now,
            EndedAtServer = now, PlannedSeconds = 900, Status = SessionStatus.Completed,
            ScoringStatus = ScoringStatus.Scored, ScoringLocalDate = new DateOnly(2020, 1, 15),
            TreeIsValid = true, TreeTaskType = TaskType.Coding, TreeBranchAttached = false });
        await db.SaveChangesAsync();
        await using var blocker = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await blocker.OpenAsync();
        await using var blockerTx = await blocker.BeginTransactionAsync();
        await using (var lockCmd = new Npgsql.NpgsqlCommand("SELECT id FROM users WHERE id = @owner FOR UPDATE", blocker, blockerTx))
        {
            lockCmd.Parameters.AddWithValue("owner", owner);
            await lockCmd.ExecuteScalarAsync();
        }
        var read = client.GetAsync("/tree/months/2020-01");
        var update = client.PutAsJsonAsync($"/work-items/{itemId}", new { title = "Updated", type = "Coding", complexity = "S" });
        await using var observer = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await observer.OpenAsync();
        var waitersObserved = false;
        for (var i = 0; i < 200; i++)
        {
            await using var query = new Npgsql.NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%SELECT * FROM users WHERE id =%FOR UPDATE%'", observer);
            if ((long)(await query.ExecuteScalarAsync())! >= 2) { waitersObserved = true; break; }
            await Task.Delay(25);
        }
        await blockerTx.CommitAsync();
        Assert.True(waitersObserved, "Both operations must wait for the owner lock before proceeding.");
        var results = await Task.WhenAll(read, update).WaitAsync(TimeSpan.FromSeconds(15));
        using var readResult = results[0];
        using var updateResult = results[1];
        Assert.Equal(HttpStatusCode.OK, readResult.StatusCode);
        Assert.Equal(HttpStatusCode.OK, updateResult.StatusCode);
    }

    [Fact]
    public async Task Clusters_cover_many_sessions_and_drill_down_against_one_revision()
    {
        using var client = await LoginAsync();
        using var createA = await client.PostAsJsonAsync("/work-items", new { title = "A", type = "Coding", complexity = "S" });
        using var createB = await client.PostAsJsonAsync("/work-items", new { title = "B", type = "Coding", complexity = "S" });
        var itemA = (await createA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var itemB = (await createB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var ownerId = await db.WorkItems.Where(w => w.Id == itemA).Select(w => w.UserId).SingleAsync();
        var workItems = new List<Guid> { itemA, itemB };
        for (var i = 0; i < 38; i++)
        {
            var item = new WorkItem { UserId = ownerId, Title = $"Task {i}", Type = TaskType.Coding,
                Complexity = Complexity.S, Status = WorkItemStatus.Open };
            db.WorkItems.Add(item);
            workItems.Add(item.Id);
        }
        await db.SaveChangesAsync();
        var now = DateTimeOffset.UtcNow;
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh")).DateTime);
        for (var i = 0; i < 205; i++)
            db.Sessions.Add(new Session { UserId = ownerId, WorkItemId = workItems[i % workItems.Count],
                StartedAtServer = now, EndedAtServer = now, PlannedSeconds = 900, Status = SessionStatus.Completed,
                ScoringStatus = ScoringStatus.Scored, ScoringLocalDate = day, TreeIsValid = true,
                TreeTaskType = TaskType.Coding, TreeBranchAttached = i % 3 == 0 });
        await db.SaveChangesAsync();
        var month = day.ToString("yyyy-MM");
        using var first = await client.GetAsync($"/tree/months/{month}?pageSize=30");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var snapshot = await first.Content.ReadFromJsonAsync<JsonElement>();
        var token = snapshot.GetProperty("snapshotToken").GetString()!;
        var clusters = snapshot.GetProperty("clusters").EnumerateArray().ToArray();
        Assert.InRange(clusters.Length, 1, 384);
        Assert.Equal(205, clusters.Sum(c => c.GetProperty("count").GetInt32()));
        var collected = new HashSet<Guid>();
        foreach (var cluster in clusters)
        {
            var clusterId = cluster.GetProperty("id").GetString()!;
            string? cursor = null;
            var count = 0;
            do
            {
                var url = $"/tree/months/{month}?pageSize=30&cluster={Uri.EscapeDataString(clusterId)}&snapshotToken={Uri.EscapeDataString(token)}" +
                    (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
                using var response = await client.GetAsync(url);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var page = await response.Content.ReadFromJsonAsync<JsonElement>();
                var sessions = page.GetProperty("items").EnumerateArray()
                    .SelectMany(item => item.GetProperty("sessions").EnumerateArray()).ToArray();
                Assert.InRange(sessions.Length, 1, 30);
                foreach (var session in sessions)
                {
                    Assert.True(collected.Add(session.GetProperty("id").GetGuid()));
                    Assert.Equal(cluster.GetProperty("status").GetString(), session.GetProperty("status").GetString());
                    Assert.Equal(cluster.GetProperty("placement").GetString(), session.GetProperty("placement").GetString());
                    count++;
                }
                cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : page.GetProperty("nextCursor").GetString();
            } while (cursor is not null);
            Assert.Equal(cluster.GetProperty("count").GetInt32(), count);
        }
        Assert.Equal(205, collected.Count);
        using var other = await LoginAsync();
        var firstCluster = clusters[0].GetProperty("id").GetString()!;
        using var foreign = await other.GetAsync($"/tree/months/{month}?pageSize=30&cluster={Uri.EscapeDataString(firstCluster)}&snapshotToken={Uri.EscapeDataString(token)}");
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        using var invalidCluster = await client.GetAsync($"/tree/months/{month}?pageSize=30&cluster=999-valid-branch&snapshotToken={Uri.EscapeDataString(token)}");
        Assert.Equal(HttpStatusCode.BadRequest, invalidCluster.StatusCode);
        using var update = await client.PutAsJsonAsync($"/work-items/{itemA}", new { title = "Changed", type = "Coding", complexity = "S" });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        using var stale = await client.GetAsync($"/tree/months/{month}?pageSize=30&cluster={Uri.EscapeDataString(clusters[0].GetProperty("id").GetString()!)}&snapshotToken={Uri.EscapeDataString(token)}");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task A_streak_beyond_the_bounded_window_is_reported_as_unknown_not_as_exact()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Long streak", type = "Coding", complexity = "S" });
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var ownerId = await db.WorkItems.Where(w => w.Id == itemId).Select(w => w.UserId).SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh")).DateTime);
        for (var i = 0; i < 367; i++)
            db.Sessions.Add(new Session { UserId = ownerId, WorkItemId = itemId, StartedAtServer = now,
                EndedAtServer = now, PlannedSeconds = 900, Status = SessionStatus.Completed,
                ScoringStatus = ScoringStatus.Scored, ScoringLocalDate = localDate.AddDays(-i),
                TreeIsValid = true, TreeTaskType = TaskType.Coding, TreeBranchAttached = false });
        await db.SaveChangesAsync();
        using var response = await client.GetAsync($"/tree/months/{localDate:yyyy-MM}?pageSize=1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("streakIncomplete").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("streak").ValueKind);
    }

    [Fact]
    public async Task Keyset_pages_keep_all_ids_for_more_than_one_hundred_sessions()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Many sessions", type = "Coding", complexity = "S" });
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var ownerId = await db.WorkItems.Where(w => w.Id == itemId).Select(w => w.UserId).SingleAsync();
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh")).DateTime);
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 105; i++)
            db.Sessions.Add(new Session { UserId = ownerId, WorkItemId = itemId, StartedAtServer = now,
                EndedAtServer = now, PlannedSeconds = 900, Status = SessionStatus.Completed,
                ScoringStatus = ScoringStatus.Scored, ScoringLocalDate = localDate,
                TreeIsValid = false, TreeTaskType = TaskType.Coding, TreeBranchAttached = false });
        await db.SaveChangesAsync();
        var month = localDate.ToString("yyyy-MM");
        var ids = new HashSet<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var url = $"/tree/months/{month}?pageSize=40" +
                (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
            using var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(105, body.GetProperty("totalSessions").GetInt32());
            var sessions = body.GetProperty("items").EnumerateArray()
                .SelectMany(item => item.GetProperty("sessions").EnumerateArray()).ToArray();
            Assert.InRange(sessions.Length, 1, 40);
            foreach (var session in sessions) Assert.True(ids.Add(session.GetProperty("id").GetGuid()));
            cursor = body.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null :
                body.GetProperty("nextCursor").GetString();
            pages++;
            Assert.InRange(pages, 1, 3);
        } while (cursor is not null);
        Assert.Equal(105, ids.Count);
        Assert.Equal(3, pages);
    }

    [Fact]
    public async Task Monthly_type_totals_are_exact_decimal_strings()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Credits", type = "Coding", complexity = "S" });
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var start = await client.PostAsJsonAsync("/sessions/start", new { workItemId = itemId });
        var id = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        using var end = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var session = await db.Sessions.SingleAsync(s => s.Id == id);
        session.CreditedSeconds = 2147483647;
        await db.SaveChangesAsync();
        var month = session.ScoringLocalDate!.Value.ToString("yyyy-MM");
        using var response = await client.GetAsync($"/tree/months/{month}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("2147483647", page.GetProperty("creditedByType")[0].GetProperty("creditedSeconds").GetString());
    }

    [Fact]
    public async Task Empty_noncurrent_month_persists_identity_and_keeps_it_after_seed_changes()
    {
        using var client = await LoginAsync();
        using var response = await client.GetAsync("/tree/months/2001-01");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(page.GetProperty("materialized").GetBoolean());
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var user = await db.Users.SingleAsync(u => u.Id == db.MonthlyTrees.Single(t => t.Month == new DateOnly(2001, 1, 1)).UserId);
        var originalSeed = page.GetProperty("seed").GetString();
        user.Seed = user.Seed == 123 ? 124 : 123;
        await db.SaveChangesAsync();
        using var again = await client.GetAsync("/tree/months/2001-01");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var second = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(originalSeed, second.GetProperty("seed").GetString());
        Assert.Equal(page.GetProperty("rulesVersion").GetInt32(), second.GetProperty("rulesVersion").GetInt32());
    }

    [Fact]
    public async Task Session_titles_are_captured_per_scoring_and_do_not_follow_work_item_rename()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Before rename", type = "Coding", complexity = "S" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var start1 = await client.PostAsJsonAsync("/sessions/start", new { workItemId = itemId });
        var id1 = (await start1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        using var end1 = await client.PostAsJsonAsync($"/sessions/{id1}/end", new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, end1.StatusCode);
        using var rename = await client.PutAsJsonAsync($"/work-items/{itemId}", new { title = "After rename", type = "Coding", complexity = "S" });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        using var start2 = await client.PostAsJsonAsync("/sessions/start", new { workItemId = itemId });
        var id2 = (await start2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        using var end2 = await client.PostAsJsonAsync($"/sessions/{id2}/end", new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, end2.StatusCode);
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var date = await db.Sessions.Where(s => s.Id == id1).Select(s => s.ScoringLocalDate).SingleAsync();
        using var response = await client.GetAsync($"/tree/months/{date:yyyy-MM}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        var sessions = page.GetProperty("items").EnumerateArray().SelectMany(i => i.GetProperty("sessions").EnumerateArray()).ToDictionary(s => s.GetProperty("id").GetGuid());
        Assert.Equal("Before rename", sessions[id1].GetProperty("workItemTitleAtScoring").GetString());
        Assert.Equal("After rename", sessions[id2].GetProperty("workItemTitleAtScoring").GetString());
    }

    [Fact]
    public async Task Empty_month_quota_is_per_owner_and_never_blocks_existing_or_evidenced_months()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Quota", type = "Coding", complexity = "S" });
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var owner = await db.WorkItems.Where(w => w.Id == itemId).Select(w => w.UserId).SingleAsync();
        var first = new DateOnly(1800, 1, 1);
        db.MonthlyTrees.AddRange(Enumerable.Range(0, 2400).Select(i => new MonthlyTree
        {
            UserId = owner, Month = first.AddMonths(i), Seed = 5
        }));
        await db.SaveChangesAsync();
        using var existing = await client.GetAsync("/tree/months/1800-01");
        Assert.Equal(HttpStatusCode.OK, existing.StatusCode);
        using var denied = await client.GetAsync("/tree/months/2200-01");
        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
        var body = await denied.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("TREE_EMPTY_MONTH_QUOTA", body.GetProperty("code").GetString());
        var legacyDate = new DateTimeOffset(2201, 1, 15, 0, 0, 0, TimeSpan.Zero);
        db.Sessions.Add(new Session { UserId = owner, WorkItemId = itemId, StartedAtServer = legacyDate,
            EndedAtServer = legacyDate, PlannedSeconds = 900, Status = SessionStatus.Completed,
            ScoringStatus = ScoringStatus.Scored, ScoringLocalDate = new DateOnly(2201, 1, 15) });
        await db.SaveChangesAsync();
        using var legacyEvidenced = await client.GetAsync("/tree/months/2201-01");
        Assert.Equal(HttpStatusCode.OK, legacyEvidenced.StatusCode);
        using var another = await LoginAsync();
        using var otherMonth = await another.GetAsync("/tree/months/2200-01");
        Assert.Equal(HttpStatusCode.OK, otherMonth.StatusCode);
        using var start = await client.PostAsJsonAsync("/sessions/start", new { workItemId = itemId });
        var id = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        using var end = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        var date = await db.Sessions.Where(s => s.Id == id).Select(s => s.ScoringLocalDate).SingleAsync();
        using var evidenced = await client.GetAsync($"/tree/months/{date:yyyy-MM}");
        Assert.Equal(HttpStatusCode.OK, evidenced.StatusCode);
    }

    [Fact]
    public async Task Concurrent_empty_month_requests_cannot_exceed_the_owner_quota()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Concurrent quota", type = "Coding", complexity = "S" });
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var owner = await db.WorkItems.Where(w => w.Id == itemId).Select(w => w.UserId).SingleAsync();
        var first = new DateOnly(1800, 1, 1);
        db.MonthlyTrees.AddRange(Enumerable.Range(0, 2399).Select(i => new MonthlyTree { UserId = owner, Month = first.AddMonths(i), Seed = 5 }));
        await db.SaveChangesAsync();
        var responses = await Task.WhenAll(client.GetAsync("/tree/months/2200-01"), client.GetAsync("/tree/months/2200-02"));
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.TooManyRequests);
            Assert.Equal(2400, await db.MonthlyTrees.CountAsync(t => t.UserId == owner));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task Legacy_title_is_unknown_and_a_writer_without_title_capture_cannot_close_new_session()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Current title", type = "Coding", complexity = "S" });
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var owner = await db.WorkItems.Where(w => w.Id == itemId).Select(w => w.UserId).SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var legacy = new Session { UserId = owner, WorkItemId = itemId, StartedAtServer = now, EndedAtServer = now,
            PlannedSeconds = 900, Status = SessionStatus.Completed, ScoringStatus = ScoringStatus.Scored,
            ScoringLocalDate = new DateOnly(2002, 1, 15), TreeIsValid = true, TreeTaskType = TaskType.Coding,
            TreeBranchAttached = false };
        db.Sessions.Add(legacy);
        await db.SaveChangesAsync();
        using var old = await client.GetAsync("/tree/months/2002-01");
        var oldBody = await old.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(oldBody.GetProperty("partial").GetBoolean());
        Assert.Equal(JsonValueKind.Null, oldBody.GetProperty("items")[0].GetProperty("title").ValueKind);
        Assert.Equal(JsonValueKind.Null, oldBody.GetProperty("items")[0].GetProperty("sessions")[0].GetProperty("workItemTitleAtScoring").ValueKind);
        using var start = await client.PostAsJsonAsync("/sessions/start", new { workItemId = itemId });
        var id = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("SELECT set_config('focus.monthly_tree_writer','1',true)");
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE sessions SET status=1, tree_is_valid=true, tree_task_type=2, tree_branch_attached=false WHERE id={id}"));
            Assert.Equal("P0001", error.SqlState);
            await tx.RollbackAsync();
        }
        using var end = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason = "Completed" });
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);
    }

    [Fact]
    public async Task Cancelled_legacy_sessions_do_not_make_streak_unknown_but_unknown_completed_sessions_do()
    {
        using var client = await LoginAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new { title = "Streak test", type = "Coding", complexity = "S" });
        var itemId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var owner = await db.WorkItems.Where(w => w.Id == itemId).Select(w => w.UserId).SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var day = new DateOnly(2003, 1, 15);
        db.Sessions.AddRange(
            new Session { UserId = owner, WorkItemId = itemId, StartedAtServer = now, EndedAtServer = now,
                PlannedSeconds = 900, Status = SessionStatus.Completed, ScoringStatus = ScoringStatus.Scored,
                ScoringLocalDate = day, TreeIsValid = true, TreeTaskType = TaskType.Coding,
                TreeBranchAttached = false, TreeWorkItemTitle = "Streak test" },
            new Session { UserId = owner, WorkItemId = itemId, StartedAtServer = now, EndedAtServer = now,
                PlannedSeconds = 900, Status = SessionStatus.Cancelled, ScoringLocalDate = day },
            new Session { UserId = owner, WorkItemId = itemId, StartedAtServer = now, EndedAtServer = now,
                PlannedSeconds = 900, Status = SessionStatus.Cancelled, ScoringLocalDate = null });
        await db.SaveChangesAsync();

        using var known = await client.GetAsync("/tree/months/2003-01");
        Assert.Equal(HttpStatusCode.OK, known.StatusCode);
        var knownBody = await known.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(knownBody.GetProperty("streakIncomplete").GetBoolean());
        Assert.Equal(1, knownBody.GetProperty("streak").GetInt32());
        Assert.Equal(1, knownBody.GetProperty("unknownMonthCount").GetInt32());
        Assert.True(knownBody.GetProperty("partial").GetBoolean());

        db.Sessions.Add(new Session { UserId = owner, WorkItemId = itemId, StartedAtServer = now, EndedAtServer = now,
            PlannedSeconds = 900, Status = SessionStatus.Completed, ScoringLocalDate = null, TreeIsValid = false });
        await db.SaveChangesAsync();
        using var invalid = await client.GetAsync("/tree/months/2003-01");
        var invalidBody = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(invalidBody.GetProperty("streakIncomplete").GetBoolean());
        Assert.Equal(1, invalidBody.GetProperty("streak").GetInt32());

        var unknownDay = new Session { UserId = owner, WorkItemId = itemId, StartedAtServer = now, EndedAtServer = now,
            PlannedSeconds = 900, Status = SessionStatus.Completed, ScoringLocalDate = null, TreeIsValid = true };
        db.Sessions.Add(unknownDay);
        await db.SaveChangesAsync();
        using var missingDay = await client.GetAsync("/tree/months/2003-01");
        var missingDayBody = await missingDay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(missingDayBody.GetProperty("streakIncomplete").GetBoolean());
        Assert.Equal(JsonValueKind.Null, missingDayBody.GetProperty("streak").ValueKind);
        db.Sessions.Remove(unknownDay);
        await db.SaveChangesAsync();

        db.Sessions.Add(new Session { UserId = owner, WorkItemId = itemId, StartedAtServer = now, EndedAtServer = now,
            PlannedSeconds = 900, Status = SessionStatus.Completed, ScoringLocalDate = day.AddDays(-1) });
        await db.SaveChangesAsync();
        using var unknown = await client.GetAsync("/tree/months/2003-01");
        var unknownBody = await unknown.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(unknownBody.GetProperty("streakIncomplete").GetBoolean());
        Assert.Equal(JsonValueKind.Null, unknownBody.GetProperty("streak").ValueKind);
    }

    private async Task<HttpClient> LoginAsync()
    {
        const string password = "Test-Password-123456";
        var client = fixture.Factory.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        using (var register = await client.PostAsJsonAsync("/auth/register", new { email, password, displayName = "Paging test" }))
            Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var pair = await login.Content.ReadFromJsonAsync<TokenPair>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        return client;
    }
}
