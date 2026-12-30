using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.UserModule.Contracts;
using Domain.Entities.SessionModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class WeeklyStatsIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Url = "/stats/weekly?weekStart=2026-12-07";
    private static readonly DateOnly Monday = new(2026, 12, 7);

    [Fact]
    public async Task WeekTotalsAgreeAcrossAllGroups()
    {
        using var client = fixture.Factory.CreateClient();
        var owner = await SignInAsync(client);
        using var other = fixture.Factory.CreateClient();
        var foreign = await SignInAsync(other);
        Session Minutes(int day, int minutes, TaskType type, string project) =>
            Row(owner, Monday.AddDays(day), minutes * 60, type, project);
        var cancelled = Minutes(6, 45, TaskType.Coding, "Other");
        cancelled.Status = SessionStatus.Cancelled;
        var invalid = Minutes(6, 45, TaskType.Coding, "Other");
        invalid.TreeIsValid = false;
        await InsertAsync(
            Minutes(0, 30, TaskType.Testing, "Focus_FE"),
            Minutes(1, 45, TaskType.Coding, "Focus_BE"),
            Minutes(2, 40, TaskType.CodeReview, "Focus_BE"),
            Minutes(3, 25, TaskType.Debugging, "Focus_BE"), Minutes(3, 10, TaskType.Debugging, "Focus_FE"),
            Minutes(4, 29, TaskType.Coding, "Focus_FE"), Minutes(4, 11, TaskType.Debugging, "Focus_FE"),
            Minutes(5, 46, TaskType.Coding, "Focus_BE"), Minutes(5, 24, TaskType.Debugging, "Focus_BE"),
            Minutes(-1, 30, TaskType.Learning, "Outside"), Minutes(7, 30, TaskType.Learning, "Outside"),
            cancelled, invalid, Row(foreign, Monday, 600), Row(foreign, null, 120),
            Row((owner.User, foreign.Item), Monday, 120, TaskType.Learning, "Dự án riêng tư"),
            Row((owner.User, foreign.Item), null, 120));
        using var rename = await client.PutAsJsonAsync($"/work-items/{owner.Item}", new
        {
            title = "Đổi dự án", type = "Design", complexity = "S", contextVersion = 0,
            devContext = new { projectName = "Dự án hiện tại" }
        });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);

        using var response = await client.GetAsync(Url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain("Dự án riêng tư", result.GetProperty("byProject").EnumerateArray()
            .Select(group => group.GetProperty("projectName").GetString()));
        Assert.Equal("2026-12-07", result.GetProperty("weekStart").GetString());
        Assert.Equal(15600, Credit(result));
        Assert.False(result.GetProperty("partial").GetBoolean());
        Assert.Equal(0, result.GetProperty("unknownDateCount").GetInt32());
        var days = result.GetProperty("days").EnumerateArray().ToArray();
        Assert.Equal(new long[] { 1800, 2700, 2400, 2100, 2400, 4200, 0 }, days.Select(Credit));
        for (var i = 0; i < days.Length; i++)
        {
            Assert.Equal(Monday.AddDays(i), days[i].GetProperty("date").Deserialize<DateOnly>());
            Assert.False(days[i].GetProperty("partial").GetBoolean());
        }
        var types = Groups(result, "byTaskType", "taskType");
        Assert.Equal(new Dictionary<string, long>
        {
            ["Coding"] = 7200, ["Debugging"] = 4200, ["CodeReview"] = 2400, ["Testing"] = 1800
        }, types);
        var projects = Groups(result, "byProject", "projectName");
        Assert.Equal(new Dictionary<string, long> { ["Focus_BE"] = 10800, ["Focus_FE"] = 4800 }, projects);
        Assert.Equal(Credit(result), days.Sum(Credit));
        Assert.Equal(Credit(result), types.Values.Sum());
        Assert.Equal(Credit(result), projects.Values.Sum());
    }

    [Fact]
    public async Task MissingCreditIsDistinctFromZeroAndUnknownLabelsRemainSeparate()
    {
        using var client = fixture.Factory.CreateClient();
        var owner = await SignInAsync(client);
        var old = Row(owner, Monday, 61, null, null);
        old.TreeIsValid = null;
        var unscored = Row(owner, Monday.AddDays(1), 999);
        unscored.ScoringStatus = ScoringStatus.NotScored;
        var undatedCancelled = Row(owner, null, 200);
        undatedCancelled.Status = SessionStatus.Cancelled;
        var undatedInvalid = Row(owner, null, 200);
        undatedInvalid.TreeIsValid = false;
        await InsertAsync(old, Row(owner, Monday, 59, TaskType.Coding, "Chưa xác định"),
            unscored, Row(owner, Monday.AddDays(2), null), Row(owner, Monday.AddDays(3), 0),
            Row(owner, Monday.AddDays(4), 75), Row(owner, Monday.AddDays(4), null),
            Row(owner, null, 11), undatedCancelled, undatedInvalid);

        var week = await client.GetFromJsonAsync<JsonElement>(Url);
        Assert.Equal(195, Credit(week));
        Assert.True(week.GetProperty("partial").GetBoolean());
        Assert.Equal(1, week.GetProperty("unknownDateCount").GetInt32());
        var days = week.GetProperty("days");
        Assert.Equal(120, Credit(days[0]));
        foreach (var day in new[] { days[1], days[2] })
        {
            Assert.True(day.GetProperty("partial").GetBoolean());
            Assert.Equal(JsonValueKind.Null, day.GetProperty("creditedSeconds").ValueKind);
        }
        Assert.Equal(0, Credit(days[3]));
        Assert.False(days[3].GetProperty("partial").GetBoolean());
        Assert.Equal(75, Credit(days[4]));
        Assert.True(days[4].GetProperty("partial").GetBoolean());
        var projects = week.GetProperty("byProject").EnumerateArray().ToArray();
        Assert.Equal(61, Credit(projects.Single(p => p.GetProperty("projectName").ValueKind == JsonValueKind.Null)));
        Assert.Equal(59, Credit(projects.Single(p => p.GetProperty("projectName").GetString() == "Chưa xác định")));
        var types = week.GetProperty("byTaskType").EnumerateArray().ToArray();
        Assert.Equal(61, Credit(types.Single(t => t.GetProperty("taskType").ValueKind == JsonValueKind.Null)));
        Assert.Equal(Credit(week), projects.Sum(Credit));
        Assert.Equal(Credit(week), types.Sum(Credit));
    }

    [Fact]
    public async Task UndatedZeroCreditMarksEmptyWeekPartialWithoutAssigningSeconds()
    {
        using var client = fixture.Factory.CreateClient();
        var owner = await SignInAsync(client);
        await InsertAsync(Row(owner, null, 0), Row(owner, Monday.AddDays(-1), 300));
        var week = await client.GetFromJsonAsync<JsonElement>(Url);
        Assert.Equal(1, week.GetProperty("unknownDateCount").GetInt32());
        Assert.True(week.GetProperty("partial").GetBoolean());
        Assert.Equal(0, Credit(week));
        Assert.All(week.GetProperty("days").EnumerateArray(), day =>
        {
            Assert.Equal(0, Credit(day));
            Assert.False(day.GetProperty("partial").GetBoolean());
        });
        Assert.Empty(week.GetProperty("byProject").EnumerateArray());
        Assert.Empty(week.GetProperty("byTaskType").EnumerateArray());
    }

    [Fact]
    public async Task EmptyWeekIsZeroButWeekWithOnlyMissingCreditIsNull()
    {
        using var client = fixture.Factory.CreateClient();
        var owner = await SignInAsync(client);
        var empty = await client.GetFromJsonAsync<JsonElement>(Url);
        Assert.Equal(0, Credit(empty));
        Assert.False(empty.GetProperty("partial").GetBoolean());
        Assert.Equal(7, empty.GetProperty("days").GetArrayLength());
        Assert.All(empty.GetProperty("days").EnumerateArray(), d => Assert.Equal(0, Credit(d)));
        Assert.Empty(empty.GetProperty("byProject").EnumerateArray());
        Assert.Empty(empty.GetProperty("byTaskType").EnumerateArray());

        await InsertAsync(Row(owner, Monday, null));
        var incomplete = await client.GetFromJsonAsync<JsonElement>(Url);
        Assert.Equal(JsonValueKind.Null, incomplete.GetProperty("creditedSeconds").ValueKind);
        Assert.True(incomplete.GetProperty("partial").GetBoolean());
        Assert.Equal(0, Credit(incomplete.GetProperty("days")[1]));
        Assert.Empty(incomplete.GetProperty("byProject").EnumerateArray());
        await InsertAsync(Row(owner, Monday, 0));
        var mixed = await client.GetFromJsonAsync<JsonElement>(Url);
        Assert.Equal(0, Credit(mixed));
        Assert.True(mixed.GetProperty("days")[0].GetProperty("partial").GetBoolean());
    }

    [Fact]
    public async Task YearBoundaryUsesStoredDateAndWideSums()
    {
        using var client = fixture.Factory.CreateClient();
        var owner = await SignInAsync(client);
        var start = new DateOnly(2026, 12, 28);
        await InsertAsync(Row(owner, start, int.MaxValue), Row(owner, start, 1),
            Row(owner, start.AddDays(6), 31), Row(owner, start.AddDays(7), 120));
        var week = await client.GetFromJsonAsync<JsonElement>("/stats/weekly?weekStart=2026-12-28");
        const long expected = (long)int.MaxValue + 32;
        Assert.Equal(expected, Credit(week));
        var days = week.GetProperty("days");
        Assert.Equal((long)int.MaxValue + 1, Credit(days[0]));
        Assert.Equal("2027-01-03", days[6].GetProperty("date").GetString());
        Assert.Equal(31, Credit(days[6]));
        Assert.Equal(expected, Credit(Assert.Single(week.GetProperty("byProject").EnumerateArray())));
        Assert.Equal(expected, Credit(Assert.Single(week.GetProperty("byTaskType").EnumerateArray())));
    }

    [Fact]
    public async Task RequiresAuthAndMondayWithSevenRepresentableDays()
    {
        using var client = fixture.Factory.CreateClient();
        using var denied = await client.GetAsync(Url);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        await SignInAsync(client);
        foreach (var value in new[] { "", "?weekStart=", "?weekStart=2026-12-08", "?weekStart=2026-12-06",
            "?weekStart=2026-2-02", "?weekStart=2026-02-30", "?weekStart=9999-12-27" })
        {
            using var invalid = await client.GetAsync("/stats/weekly" + value);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
    }

    private static long Credit(JsonElement row) => row.GetProperty("creditedSeconds").GetInt64();

    private static Dictionary<string, long> Groups(JsonElement week, string field, string key) =>
        week.GetProperty(field).EnumerateArray().ToDictionary(row => row.GetProperty(key).GetString()!, Credit);

    private static Session Row((Guid User, Guid Item) owner, DateOnly? date, int? seconds,
        TaskType? type = TaskType.Coding, string? project = "Focus_BE") => new()
    {
        UserId = owner.User, WorkItemId = owner.Item, Status = SessionStatus.Completed, PlannedSeconds = 900,
        StartedAtServer = new DateTimeOffset(2026, 11, 1, 1, 0, 0, TimeSpan.Zero),
        EndedAtServer = new DateTimeOffset(2026, 11, 1, 2, 0, 0, TimeSpan.Zero),
        GrossSeconds = 3600, EffectiveSeconds = 3600, CreditedSeconds = seconds,
        ScoringStatus = ScoringStatus.Scored, ScoringLocalDate = date, TreeIsValid = true,
        TreeTaskType = type, TreeProjectName = project
    };

    private async Task InsertAsync(params Session[] sessions)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        db.Sessions.AddRange(sessions);
        await db.SaveChangesAsync();
    }

    private static async Task<(Guid User, Guid Item)> SignInAsync(HttpClient client)
    {
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        const string password = "Test-Password-123456";
        using var registration = await client.PostAsJsonAsync("/auth/register", new { email, password, displayName = "Weekly" });
        registration.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password });
        var pair = await login.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<TokenPair>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        var owner = (await client.GetFromJsonAsync<JsonElement>("/auth/me")).GetProperty("id").GetGuid();
        using var created = await client.PostAsJsonAsync("/work-items", new
        {
            title = "Việc", type = "Coding", complexity = "S", devContext = new { projectName = "Dự án gốc" }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        return (owner, item);
    }
}
