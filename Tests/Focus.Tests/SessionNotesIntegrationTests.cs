using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class SessionNotesIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task RetryDoesNotDuplicateHandoff()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateItemAsync(client);
        var session = await StartAsync(client, item);
        await SaveAsync(client, session, new { quickNote = "  Thử kết nối  ", version = 0 });
        await EndAsync(client, session);
        var before = await DetailAsync(client, session);
        var request = new { done = "Đã kiểm tra", nextAction = "Thử lại", version = 1, contextVersion = 0 };

        var saved = await SaveAsync(client, session, request);
        var retry = await SaveAsync(client, session, request);
        Assert.True(JsonElement.DeepEquals(saved, retry));
        Assert.Equal(2, retry.GetProperty("version").GetInt32());
        Assert.Equal(1, retry.GetProperty("contextVersion").GetInt32());
        Assert.Equal("Thử kết nối", retry.GetProperty("quickNote").GetString());
        Assert.Equal("Đã kiểm tra", retry.GetProperty("done").GetString());
        Assert.Equal("Thử lại", retry.GetProperty("nextAction").GetString());
        var after = await DetailAsync(client, session);
        Assert.True(JsonElement.DeepEquals(saved, after.GetProperty("notes")));
        foreach (var property in before.EnumerateObject().Where(p => p.Name != "notes"))
            Assert.True(JsonElement.DeepEquals(property.Value, after.GetProperty(property.Name)), property.Name);
        await AssertStepAsync(client, item, "Thử lại", 1);

        await EditStepAsync(client, item, "Đã sửa ở máy khác", 1);
        var late = await SaveAsync(client, session, request);
        Assert.Equal(2, late.GetProperty("version").GetInt32());
        Assert.Equal("Thử lại", late.GetProperty("nextAction").GetString());
        await AssertStepAsync(client, item, "Đã sửa ở máy khác", 2);
        var quick = await SaveAsync(client, session, new { quickNote = "Cập nhật", version = 2 });
        Assert.Equal("Đã kiểm tra", quick.GetProperty("done").GetString());
        Assert.Equal("Thử lại", quick.GetProperty("nextAction").GetString());
        await AssertStepAsync(client, item, "Đã sửa ở máy khác", 2);
    }

    [Fact]
    public async Task OldSessionCannotReplaceNextAction()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateItemAsync(client);
        var first = await CompletedAsync(client, item);
        var latest = await CompletedAsync(client, item);
        await EndAsync(client, await StartAsync(client, item), "Cancelled");
        await CompletedAsync(client, await CreateItemAsync(client));

        await SaveAsync(client, latest, new { nextAction = "Mới nhất", version = 0, contextVersion = 0 });
        await ExpectAsync(client, first, new { done = "Cũ", nextAction = "Cũ", version = 0, contextVersion = 1 },
            HttpStatusCode.Conflict);
        var old = (await DetailAsync(client, first)).GetProperty("notes");
        Assert.Equal(0, old.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Null, old.GetProperty("done").ValueKind);
        Assert.Equal(JsonValueKind.Null, old.GetProperty("nextAction").ValueKind);
        await AssertStepAsync(client, item, "Mới nhất", 1);
    }

    [Fact]
    public async Task ForeignOwnerRejected()
    {
        using var client = await AuthenticatedClientAsync();
        using var other = await AuthenticatedClientAsync();
        using var anonymous = fixture.Factory.CreateClient();
        var item = await CreateItemAsync(client);
        var session = await CompletedAsync(client, item);
        var request = new { quickNote = "Riêng tư", nextAction = "A", version = 0, contextVersion = 0 };
        await ExpectAsync(anonymous, session, request, HttpStatusCode.Unauthorized);
        await ExpectAsync(other, session, request, HttpStatusCode.NotFound);
        await ExpectAsync(client, Guid.CreateVersion7(), request, HttpStatusCode.NotFound);
        await SaveAsync(client, session, request);
        using var read = await other.GetAsync($"/sessions/{session}");
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        await ExpectAsync(other, session, request, HttpStatusCode.NotFound);
        await AssertStepAsync(client, item, "A", 1);
    }

    [Fact]
    public async Task Active_and_cancelled_keep_quick_notes_but_reject_handoffs()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateItemAsync(client);
        var session = await StartAsync(client, item);
        await SaveAsync(client, session, new { quickNote = "Nháp", version = 0 });
        foreach (var status in new[] { "Active", "Cancelled" })
        {
            if (status == "Cancelled") await EndAsync(client, session, status);
            await ExpectAsync(client, session, new { quickNote = "Không lưu", done = "A", version = 1 },
                HttpStatusCode.Conflict);
            await ExpectAsync(client, session, new { nextAction = "B", version = 1, contextVersion = 0 },
                HttpStatusCode.Conflict);
            var detail = await DetailAsync(client, session);
            Assert.Equal(status, detail.GetProperty("status").GetString());
            Assert.Equal("Nháp", detail.GetProperty("notes").GetProperty("quickNote").GetString());
            await AssertStepAsync(client, item, null, 0);
        }
        var saved = await SaveAsync(client, session, new { quickNote = "Gửi lại", version = 1 });
        Assert.Equal("Gửi lại", saved.GetProperty("quickNote").GetString());
        Assert.Equal(2, saved.GetProperty("version").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stale_first_clear_after_a_quick_note_is_not_a_successful_retry(bool separateStepEdit)
    {
        using var client = await AuthenticatedClientAsync();
        using var create = await client.PostAsJsonAsync("/work-items", new
        {
            title = "A", type = "Coding", complexity = "S",
            devContext = new { projectName = "Dự án", nextAction = "Đang làm" }
        });
        var item = (await create.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetGuid();
        var session = await CompletedAsync(client, item);
        await SaveAsync(client, session, new { quickNote = "Khác", version = 0 });
        if (separateStepEdit) await EditStepAsync(client, item, "Đã đổi", 0);
        var contextVersion = separateStepEdit ? 1 : 0;

        await ExpectAsync(client, session, new { nextAction = (string?)null, version = 0, contextVersion = 0 },
            HttpStatusCode.Conflict);
        await AssertStepAsync(client, item, separateStepEdit ? "Đã đổi" : "Đang làm", contextVersion);
        var clear = new { nextAction = (string?)null, version = 1, contextVersion };
        var saved = await SaveAsync(client, session, clear);
        Assert.Equal(2, saved.GetProperty("version").GetInt32());
        Assert.True(JsonElement.DeepEquals(saved, await SaveAsync(client, session, clear)));
        await AssertStepAsync(client, item, null, contextVersion + 1);
        await EditStepAsync(client, item, "Sửa riêng", contextVersion + 1);
        var retry = await SaveAsync(client, session, clear);
        Assert.Equal(2, retry.GetProperty("version").GetInt32());
        await ExpectAsync(client, session, new { nextAction = (string?)null, version = 0, contextVersion },
            HttpStatusCode.Conflict);
        await ExpectAsync(client, session, new { nextAction = (string?)null, version = 1, contextVersion = contextVersion + 1 },
            HttpStatusCode.Conflict);
        await AssertStepAsync(client, item, "Sửa riêng", contextVersion + 2);
    }

    [Fact]
    public async Task Work_item_edit_since_form_open_rejects_the_entire_handoff()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateItemAsync(client);
        var session = await CompletedAsync(client, item);
        await EditStepAsync(client, item, "Sửa riêng", 0);
        await ExpectAsync(client, session, new { done = "Cũ", nextAction = "Ghi đè", version = 0, contextVersion = 0 },
            HttpStatusCode.Conflict);
        var notes = (await DetailAsync(client, session)).GetProperty("notes");
        Assert.Equal(0, notes.GetProperty("version").GetInt32());
        Assert.Equal(1, notes.GetProperty("contextVersion").GetInt32());
        Assert.Equal(JsonValueKind.Null, notes.GetProperty("done").ValueKind);
        await AssertStepAsync(client, item, "Sửa riêng", 1);
    }

    [Fact]
    public async Task Concurrent_different_notes_have_one_winner_and_stale_edits_are_rejected()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateItemAsync(client);
        var session = await CompletedAsync(client, item);
        var path = $"/sessions/{session}/notes";
        var writes = await Task.WhenAll(
            client.PutAsJsonAsync(path, new { done = "A", nextAction = "A", version = 0, contextVersion = 0 }),
            client.PutAsJsonAsync(path, new { done = "B", nextAction = "B", version = 0, contextVersion = 0 }));
        using var winner = Assert.Single(writes, r => r.StatusCode == HttpStatusCode.OK);
        using var loser = Assert.Single(writes, r => r.StatusCode == HttpStatusCode.Conflict);
        await ExpectAsync(client, session, new { quickNote = "Ghi đè", version = 0 }, HttpStatusCode.Conflict);
        var notes = (await DetailAsync(client, session)).GetProperty("notes");
        Assert.True(JsonElement.DeepEquals(await winner.Content.ReadFromJsonAsync<JsonElement>(), notes));
        Assert.Equal(1, notes.GetProperty("version").GetInt32());
        var action = notes.GetProperty("nextAction").GetString();
        Assert.Equal(action, notes.GetProperty("done").GetString());
        await AssertStepAsync(client, item, action, 1);
    }

    [Fact]
    public async Task Omitted_values_stay_and_explicit_null_or_whitespace_clears_only_named_fields()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateItemAsync(client);
        var session = await CompletedAsync(client, item);
        var text = new string('x', 2000);
        await SaveAsync(client, session,
            new { quickNote = text, done = text, nextAction = new string('y', 500), version = 0, contextVersion = 0 });
        var partial = await SaveAsync(client, session, new { done = (string?)null, version = 1 });
        Assert.Equal(text, partial.GetProperty("quickNote").GetString());
        Assert.Equal(JsonValueKind.Null, partial.GetProperty("done").ValueKind);
        Assert.Equal(1, partial.GetProperty("contextVersion").GetInt32());
        var cleared = await SaveAsync(client, session,
            new { quickNote = " \t ", nextAction = (string?)null, version = 2, contextVersion = 1 });
        Assert.Equal(3, cleared.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("quickNote").ValueKind);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("nextAction").ValueKind);
        await AssertStepAsync(client, item, null, 2);
    }

    [Fact]
    public async Task Invalid_versions_empty_payload_and_oversized_notes_leave_data_unchanged()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateItemAsync(client);
        var session = await CompletedAsync(client, item);
        foreach (var request in new object[]
        {
            new { quickNote = "No version" }, new { quickNote = "A", version = -1 }, new { version = 0 },
            new { nextAction = (string?)null, version = 0 }, new { nextAction = "A", version = 0, contextVersion = -1 },
            new { quickNote = new string('a', 2001), version = 0 }, new { done = new string('b', 2001), version = 0 },
            new { nextAction = new string('c', 501), version = 0, contextVersion = 0 }, new { quickNote = "a\0b", version = 0 }
        })
            await ExpectAsync(client, session, request, HttpStatusCode.BadRequest);
        var notes = (await DetailAsync(client, session)).GetProperty("notes");
        Assert.Equal(0, notes.GetProperty("version").GetInt32());
        await AssertStepAsync(client, item, null, 0);
    }

    [Fact]
    public async Task Failed_commit_rolls_back_both_session_notes_and_the_work_item()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateItemAsync(client);
        var session = await CompletedAsync(client, item);
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION abort_handoff() RETURNS trigger AS $$
            BEGIN RAISE EXCEPTION 'handoff-rollback'; END; $$ LANGUAGE plpgsql;
            CREATE CONSTRAINT TRIGGER trg_abort_handoff AFTER UPDATE ON work_items
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION abort_handoff();
            """);
        try
        {
            var failure = await Assert.ThrowsAsync<PostgresException>(() => client.PutAsJsonAsync($"/sessions/{session}/notes",
                new { done = "A", nextAction = "B", version = 0, contextVersion = 0 }));
            Assert.Equal("handoff-rollback", failure.MessageText);
            var notes = (await DetailAsync(client, session)).GetProperty("notes");
            Assert.Equal(0, notes.GetProperty("version").GetInt32());
            Assert.Equal(JsonValueKind.Null, notes.GetProperty("done").ValueKind);
            Assert.Equal(JsonValueKind.Null, notes.GetProperty("nextAction").ValueKind);
            await AssertStepAsync(client, item, null, 0);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER trg_abort_handoff ON work_items; DROP FUNCTION abort_handoff();");
        }
    }

    private static async Task<JsonElement> SaveAsync(HttpClient client, Guid id, object request)
    {
        using var response = await client.PutAsJsonAsync($"/sessions/{id}/notes", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task ExpectAsync(HttpClient client, Guid id, object request, HttpStatusCode expected)
    {
        using var response = await client.PutAsJsonAsync($"/sessions/{id}/notes", request);
        Assert.Equal(expected, response.StatusCode);
    }

    private static Task<JsonElement> DetailAsync(HttpClient client, Guid session) =>
        client.GetFromJsonAsync<JsonElement>($"/sessions/{session}");

    private static async Task EditStepAsync(HttpClient client, Guid item, string nextAction, int contextVersion)
    {
        using var response = await client.PutAsJsonAsync($"/work-items/{item}",
            new { title = "A", type = "Coding", complexity = "S", devContext = new { nextAction }, contextVersion });
        response.EnsureSuccessStatusCode();
    }

    private static async Task AssertStepAsync(HttpClient client, Guid item, string? nextAction, int version)
    {
        var body = await client.GetFromJsonAsync<JsonElement>($"/work-items/{item}");
        Assert.Equal(version, body.GetProperty("contextVersion").GetInt32());
        var context = body.GetProperty("devContext");
        Assert.Equal("Dự án", context.GetProperty("projectName").GetString());
        Assert.Equal(nextAction, context.GetProperty("nextAction").GetString());
    }

    private static async Task<Guid> CreateItemAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/work-items",
            new { title = "A", type = "Coding", complexity = "S", devContext = new { projectName = "Dự án" } });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> StartAsync(HttpClient client, Guid workItemId)
    {
        using var response = await client.PostAsJsonAsync("/sessions/start", new { workItemId, plannedSeconds = 900 });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
    }

    private static async Task EndAsync(HttpClient client, Guid id, string reason = "Completed")
    {
        using var response = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason });
        response.EnsureSuccessStatusCode();
    }

    private static async Task<Guid> CompletedAsync(HttpClient client, Guid item)
    {
        var session = await StartAsync(client, item);
        await EndAsync(client, session);
        return session;
    }

    private async Task<HttpClient> AuthenticatedClientAsync()
    {
        var client = fixture.Factory.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        const string password = "Test-Password-123456";
        using var registered = await client.PostAsJsonAsync("/auth/register", new { email, password, displayName = "Notes" });
        registered.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password });
        var pair = await login.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        return client;
    }
}
