using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class SessionStartIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Password = "Test-Password-123456";

    [Fact]
    public async Task Start_returns_201_with_stored_server_time()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Focus");

        using var response = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = item, plannedSeconds = 1800 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(item, body.GetProperty("workItemId").GetGuid());
        Assert.Equal(1800, body.GetProperty("plannedSeconds").GetInt32());
        Assert.Equal("Active", body.GetProperty("status").GetString());
        var started = body.GetProperty("serverStartTime").GetDateTimeOffset();
        Assert.True(started <= DateTimeOffset.UtcNow && started > DateTimeOffset.UtcNow.AddMinutes(-1));
        var sessionId = body.GetProperty("sessionId").GetGuid();
        Assert.Equal($"/sessions/{sessionId}", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Start_without_planned_uses_user_default_in_minutes()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Default plan");
        using var response = await client.PostAsJsonAsync("/sessions/start", new { workItemId = item });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3000, body.GetProperty("plannedSeconds").GetInt32());
    }

    [Theory]
    [InlineData(899)]
    [InlineData(5401)]
    public async Task Start_rejects_out_of_bounds_planned(int planned)
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Bounds");
        using var response = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = item, plannedSeconds = planned });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Start_rejects_missing_foreign_and_closed_items()
    {
        using var client = await AuthenticatedClientAsync();
        using var other = await AuthenticatedClientAsync();
        var open = await CreateIdAsync(client, "Open");
        var foreign = await CreateIdAsync(other, "Foreign");
        var done = await CreateIdAsync(client, "Done");
        Assert.Equal(HttpStatusCode.OK,
            (await client.PatchAsJsonAsync($"/work-items/{done}/status", new { status = "Done" })).StatusCode);

        using (var missing = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = Guid.CreateVersion7() }))
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using (var foreignStart = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = foreign }))
            Assert.Equal(HttpStatusCode.NotFound, foreignStart.StatusCode);
        using (var closed = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = done }))
            Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        using (var valid = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = open }))
            Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
    }

    [Fact]
    public async Task Second_start_returns_409_with_current_session_id()
    {
        using var client = await AuthenticatedClientAsync();
        var first = await CreateIdAsync(client, "First");
        var second = await CreateIdAsync(client, "Second");

        var started = await (await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = first })).Content.ReadFromJsonAsync<JsonElement>();
        var sessionId = started.GetProperty("sessionId").GetGuid();

        using var response = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = second });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(sessionId, body.GetProperty("sessionId").GetGuid());
    }

    [Fact]
    public async Task Concurrent_starts_allow_exactly_one_active_session()
    {
        using var client = await AuthenticatedClientAsync();
        var first = await CreateIdAsync(client, "First");
        var second = await CreateIdAsync(client, "Second");

        var results = await Task.WhenAll(
            client.PostAsJsonAsync("/sessions/start", new { workItemId = first }),
            client.PostAsJsonAsync("/sessions/start", new { workItemId = second }));
        var codes = new List<HttpStatusCode> { results[0].StatusCode, results[1].StatusCode };
        results[0].Dispose();
        results[1].Dispose();
        Assert.Contains(HttpStatusCode.Created, codes);
        Assert.Contains(HttpStatusCode.Conflict, codes);
    }

    [Fact]
    public async Task Start_delete_race_has_no_500_or_dangling_state()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateIdAsync(client, "Racy");

        var results = await Task.WhenAll(
            client.PostAsJsonAsync("/sessions/start", new { workItemId = item }),
            client.DeleteAsync($"/work-items/{item}"));
        var startCode = results[0].StatusCode;
        var deleteCode = results[1].StatusCode;
        results[0].Dispose();
        results[1].Dispose();

        // Thắng delete thì start 404; thắng start thì delete 409. Không 500.
        Assert.True((startCode, deleteCode) is
            (HttpStatusCode.Created, HttpStatusCode.Conflict) or
            (HttpStatusCode.NotFound, HttpStatusCode.NoContent),
            $"start={startCode} delete={deleteCode}");
    }

    [Fact]
    public async Task Delete_item_with_session_returns_409_and_keeps_links()
    {
        using var client = await AuthenticatedClientAsync();
        var a = await CreateIdAsync(client, "A");
        var b = await CreateIdAsync(client, "B");
        Assert.Equal(HttpStatusCode.Created, await StatusOfPost(client, $"/work-items/{a}/dependencies", b));
        using (var started = await client.PostAsJsonAsync("/sessions/start", new { workItemId = a }))
            Assert.Equal(HttpStatusCode.Created, started.StatusCode);

        using (var deleted = await client.DeleteAsync($"/work-items/{a}"))
            Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);

        var detail = await GetAsync(client, $"/work-items/{a}");
        Assert.Equal(new List<Guid> { b }, detail.GetProperty("dependsOnWorkItemIds").EnumerateArray().Select(x => x.GetGuid()));
    }

    [Fact]
    public async Task Start_requires_authentication()
    {
        using var client = fixture.Factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/sessions/start",
            new { workItemId = Guid.CreateVersion7() });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<HttpStatusCode> StatusOfPost(HttpClient client, string url, Guid dependsOn)
    {
        using var response = await client.PostAsJsonAsync(url, new { dependsOnWorkItemId = dependsOn });
        return response.StatusCode;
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
            new { email, password = Password, displayName = "Starter" })) { }
        var pair = await (await client.PostAsJsonAsync("/auth/login",
            new { email, password = Password }))
            .Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        return client;
    }
}
