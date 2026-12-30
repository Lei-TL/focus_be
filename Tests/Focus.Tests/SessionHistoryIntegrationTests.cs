using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.UserModule.Contracts;
using Domain.Entities.SessionModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class SessionHistoryIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset End = new(2026, 11, 29, 17, 5, 0, TimeSpan.Zero);
    private static readonly DateOnly Monday = new(2026, 11, 30);

    [Fact]
    public async Task StableCursorWithTiedEndTimes()
    {
        using var client = fixture.Factory.CreateClient();
        var (owner, item) = await SignInAsync(client);
        var tied = new[] { Closed(owner, item, 0), Closed(owner, item, 0) };
        await InsertAsync(tied);
        var ids = tied.Select(s => s.Id).OrderDescending().ToArray();

        using var first = await client.GetAsync("/sessions?pageSize=1");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(first.Headers.CacheControl?.NoStore);
        var page = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(ids[0], Only(page).GetProperty("sessionId").GetGuid());
        var cursor = page.GetProperty("nextCursor").GetString()!;
        Assert.Matches("^[a-zA-Z0-9_-]+$", cursor);
        Assert.DoesNotContain(owner.ToString(), page.GetRawText(), StringComparison.OrdinalIgnoreCase);

        await InsertAsync(Closed(owner, item, 1));
        var next = await client.GetFromJsonAsync<JsonElement>($"/sessions?pageSize=1&cursor={cursor}");
        Assert.Equal(ids[1], Only(next).GetProperty("sessionId").GetGuid());
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextCursor").ValueKind);

        foreach (var query in new[] { "pageSize=2", "pageSize=1&from=2026-11-30", "pageSize=1&to=2026-12-06",
            "pageSize=1&status=Completed", $"pageSize=1&workItemId={item}" })
        {
            using var changed = await client.GetAsync($"/sessions?{query}&cursor={cursor}");
            Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);
        }
        var tampered = (cursor[0] == 'A' ? 'B' : 'A') + cursor[1..];
        using var invalid = await client.GetAsync($"/sessions?pageSize=1&cursor={tampered}");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        const string limits = "from=2026-11-30&to=2026-12-06&status=Completed&pageSize=1";
        var filteredUrl = $"/sessions?{limits}&workItemId={item}";
        var filtered = await client.GetFromJsonAsync<JsonElement>(filteredUrl);
        var filteredCursor = filtered.GetProperty("nextCursor").GetString();
        var filteredNext = await client.GetFromJsonAsync<JsonElement>($"{filteredUrl}&cursor={filteredCursor}");
        Assert.Equal(ids[0], Only(filteredNext).GetProperty("sessionId").GetGuid());
        using var other = fixture.Factory.CreateClient();
        await SignInAsync(other);
        using var foreign = await other.GetAsync($"/sessions?pageSize=1&cursor={cursor}");
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
    }

    [Fact]
    public async Task MonthBoundaryUsesStoredDate()
    {
        using var client = fixture.Factory.CreateClient();
        var (owner, item) = await SignInAsync(client);
        using var other = fixture.Factory.CreateClient();
        var (foreignOwner, foreignItem) = await SignInAsync(other);
        var monday = Closed(owner, item, 0);
        var sunday = Closed(owner, item, 6);
        var old = Closed(owner, item, 2);
        old.ScoringLocalDate = null;
        old.TreeWorkItemTitle = null;
        old.TreeProjectName = null;
        var foreign = Closed(foreignOwner, foreignItem, 2);
        foreign.ScoringLocalDate = null;
        await InsertAsync(monday, sunday, Closed(owner, item, -1), Closed(owner, item, 7), old,
            Closed(foreignOwner, foreignItem, 3), foreign);

        var week = await client.GetFromJsonAsync<JsonElement>("/sessions?from=2026-11-30&to=2026-12-06");
        var rows = week.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { sunday.Id, monday.Id }, rows.Select(x => x.GetProperty("sessionId").GetGuid()));
        Assert.Equal(1, week.GetProperty("unknownDateCount").GetInt32());
        Assert.Equal("2026-11-30", rows[1].GetProperty("scoringLocalDate").GetString());
        Assert.Equal(End, rows[1].GetProperty("serverEndTime").GetDateTimeOffset());
        Assert.Equal(monday.StartedAtServer, rows[1].GetProperty("serverStartTime").GetDateTimeOffset());
        Assert.Equal("Tiêu đề khi chấm", rows[1].GetProperty("workItemTitleAtScoring").GetString());
        Assert.Equal("API cũ", rows[1].GetProperty("projectNameAtScoring").GetString());
        Assert.Equal("Coding", rows[1].GetProperty("taskTypeAtScoring").GetString());

        var from = await client.GetFromJsonAsync<JsonElement>("/sessions?from=2026-12-06");
        Assert.Equal(2, from.GetProperty("items").GetArrayLength());
        Assert.Equal(1, from.GetProperty("unknownDateCount").GetInt32());
        var to = await client.GetFromJsonAsync<JsonElement>("/sessions?to=2026-11-30");
        Assert.Equal(2, to.GetProperty("items").GetArrayLength());
        Assert.Equal(1, to.GetProperty("unknownDateCount").GetInt32());
        var all = await client.GetFromJsonAsync<JsonElement>("/sessions");
        Assert.Equal(5, all.GetProperty("items").GetArrayLength());
        Assert.Equal(1, all.GetProperty("unknownDateCount").GetInt32());
        var legacy = all.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("sessionId").GetGuid() == old.Id);
        foreach (var key in new[] { "scoringLocalDate", "workItemTitleAtScoring", "projectNameAtScoring" })
            Assert.Equal(JsonValueKind.Null, legacy.GetProperty(key).ValueKind);
        var hidden = await client.GetFromJsonAsync<JsonElement>($"/sessions?workItemId={foreignItem}");
        Assert.Empty(hidden.GetProperty("items").EnumerateArray());
        Assert.Equal(0, hidden.GetProperty("unknownDateCount").GetInt32());
    }

    [Fact]
    public async Task LatestCompletedSkipsCancelled()
    {
        using var client = fixture.Factory.CreateClient();
        var (owner, item) = await SignInAsync(client);
        var other = await CreateItemAsync(client);
        var handoff = Closed(owner, item, 1);
        handoff.QuickNote = "Cần xem lại";
        handoff.Done = "Đã xử lý";
        handoff.NextAction = "Chạy kiểm thử";
        handoff.NotesVersion = 2;
        var latest = Closed(owner, other, 2);
        var cancelled = Closed(owner, item, 3);
        cancelled.Status = SessionStatus.Cancelled;
        cancelled.CreditedSeconds = 0;
        cancelled.ScoringLocalDate = null;
        await InsertAsync(handoff, latest, cancelled);
        using var active = await client.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        Assert.Equal(HttpStatusCode.Created, active.StatusCode);

        var recent = await client.GetFromJsonAsync<JsonElement>("/sessions?status=Completed&pageSize=1");
        Assert.Equal(latest.Id, Only(recent).GetProperty("sessionId").GetGuid());
        Assert.Equal(0, recent.GetProperty("unknownDateCount").GetInt32());
        var selected = await client.GetFromJsonAsync<JsonElement>($"/sessions?workItemId={item}&status=Completed&pageSize=1");
        var row = Only(selected);
        Assert.Equal(handoff.Id, row.GetProperty("sessionId").GetGuid());
        Assert.Equal(item, row.GetProperty("workItemId").GetGuid());
        Assert.Equal("Completed", row.GetProperty("status").GetString());
        Assert.Equal(600, row.GetProperty("grossSeconds").GetInt32());
        Assert.Equal(570, row.GetProperty("effectiveSeconds").GetInt32());
        Assert.Equal(560, row.GetProperty("creditedSeconds").GetInt32());
        var notes = row.GetProperty("notes");
        Assert.Equal("Cần xem lại", notes.GetProperty("quickNote").GetString());
        Assert.Equal("Đã xử lý", notes.GetProperty("done").GetString());
        Assert.Equal("Chạy kiểm thử", notes.GetProperty("nextAction").GetString());
        Assert.Equal(2, notes.GetProperty("version").GetInt32());
        Assert.Equal(0, notes.GetProperty("contextVersion").GetInt32());
        var cancelledOnly = await client.GetFromJsonAsync<JsonElement>("/sessions?status=Cancelled");
        Assert.Equal(cancelled.Id, Only(cancelledOnly).GetProperty("sessionId").GetGuid());
        var all = await client.GetFromJsonAsync<JsonElement>("/sessions");
        Assert.Equal(3, all.GetProperty("items").GetArrayLength());
        using var current = await client.GetAsync("/sessions/current");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
    }

    [Fact]
    public async Task HistoryValidatesFiltersAndBoundsQueries()
    {
        var counter = new ReaderCounter();
        using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<FocusDbContext>(options => options.AddInterceptors(counter))));
        using var client = factory.CreateClient();
        using var denied = await client.GetAsync("/sessions");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var (owner, item) = await SignInAsync(client);
        var empty = await client.GetFromJsonAsync<JsonElement>("/sessions");
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        Assert.Equal(0, empty.GetProperty("unknownDateCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("nextCursor").ValueKind);
        foreach (var query in new[] { "from=2026-12-06&to=2026-12-05", "from=30-11-2026", "to=2026-11-31",
            "pageSize=0", "pageSize=101", "status=Active", "status=1", "workItemId=x", "cursor=not_valid" })
        {
            using var invalid = await client.GetAsync("/sessions?" + query);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        await InsertAsync(Enumerable.Range(0, 21).Select(day => Closed(owner, item, day)).ToArray());
        var standard = await client.GetFromJsonAsync<JsonElement>("/sessions");
        Assert.Equal(20, standard.GetProperty("items").GetArrayLength());
        counter.Count = 0;
        await client.GetFromJsonAsync<JsonElement>("/sessions?pageSize=1");
        var one = counter.Count;
        Assert.InRange(one, 1, 2);
        counter.Count = 0;
        var full = await client.GetFromJsonAsync<JsonElement>("/sessions?pageSize=100");
        Assert.Equal(21, full.GetProperty("items").GetArrayLength());
        Assert.Equal(one, counter.Count);
    }

    private static JsonElement Only(JsonElement page) => Assert.Single(page.GetProperty("items").EnumerateArray());

    private static Session Closed(Guid owner, Guid item, int day) => new()
    {
        UserId = owner, WorkItemId = item, Status = SessionStatus.Completed,
        StartedAtServer = End.AddDays(day).AddMinutes(-10), EndedAtServer = End.AddDays(day),
        GrossSeconds = 600, PlannedSeconds = 900, EffectiveSeconds = 570, CreditedSeconds = 560,
        ScoringStatus = ScoringStatus.Scored, ScoringLocalDate = Monday.AddDays(day), TreeTaskType = TaskType.Coding,
        TreeWorkItemTitle = "Tiêu đề khi chấm", TreeProjectName = "API cũ"
    };

    private async Task InsertAsync(params Session[] sessions)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        db.Sessions.AddRange(sessions);
        await db.SaveChangesAsync();
    }

    private static async Task<(Guid Owner, Guid Item)> SignInAsync(HttpClient client)
    {
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        const string password = "Test-Password-123456";
        using var registration = await client.PostAsJsonAsync("/auth/register", new { email, password, displayName = "History" });
        registration.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password });
        var pair = await login.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<TokenPair>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        var owner = (await client.GetFromJsonAsync<JsonElement>("/auth/me")).GetProperty("id").GetGuid();
        return (owner, await CreateItemAsync(client));
    }

    private static async Task<Guid> CreateItemAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/work-items",
            new { title = "Tiêu đề hiện tại", type = "Design", complexity = "S", devContext = new { projectName = "API mới" } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private sealed class ReaderCounter : DbCommandInterceptor
    {
        public int Count;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Count);
            return ValueTask.FromResult(result);
        }
    }
}
