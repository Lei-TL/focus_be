using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class WorkItemResumeIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Resume_ranks_real_completions_and_only_returns_open_owned_work()
    {
        using var client = await SignInAsync();
        using var other = await SignInAsync();
        using var guest = fixture.Factory.CreateClient();

        var first = await CreateAsync(client, "Việc cũ");
        var newest = await CreateAsync(client, "Việc mới");
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(client)).ValueKind);

        var active = await StartAsync(client, first);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(client)).ValueKind);
        await EndAsync(client, active, "Completed");
        using var notes = await client.PutAsJsonAsync($"/sessions/{active}/notes",
            new { nextAction = "Thử Wi-Fi", version = 0, contextVersion = 0 });
        notes.EnsureSuccessStatusCode();

        await EndAsync(client, await StartAsync(client, newest), "Cancelled");
        var otherItem = await CreateAsync(other, "Việc của tài khoản khác");
        await EndAsync(other, await StartAsync(other, otherItem), "Completed");
        var resumed = await ReadAsync(client);
        Assert.Equal(first, resumed.GetProperty("id").GetGuid());
        Assert.Equal("Thử Wi-Fi", resumed.GetProperty("devContext").GetProperty("nextAction").GetString());
        Assert.Equal(otherItem, (await ReadAsync(other)).GetProperty("id").GetGuid());

        await EndAsync(client, await StartAsync(client, newest), "Completed");
        Assert.Equal(newest, (await ReadAsync(client)).GetProperty("id").GetGuid());
        using var closed = await client.PatchAsJsonAsync($"/work-items/{newest}/status", new { status = "Done" });
        closed.EnsureSuccessStatusCode();
        Assert.Equal(first, (await ReadAsync(client)).GetProperty("id").GetGuid());
        using var archived = await client.PatchAsJsonAsync($"/work-items/{first}/status", new { status = "Archived" });
        archived.EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(client)).ValueKind);

        using var unauthenticated = await guest.GetAsync("/work-items/resume");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
    }

    private async Task<HttpClient> SignInAsync()
    {
        var client = fixture.Factory.CreateClient();
        var email = $"resume-{Guid.NewGuid():N}@example.test";
        const string password = "Resume-Test-Password-123456";
        using var registration = await client.PostAsJsonAsync("/auth/register",
            new { email, password, displayName = "Resume Demo", timeZoneId = "Asia/Ho_Chi_Minh" });
        registration.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password });
        var token = (await login.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string title)
    {
        using var response = await client.PostAsJsonAsync("/work-items", new { title, type = "Coding", complexity = "M" });
        return (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetGuid();
    }

    private static async Task<Guid> StartAsync(HttpClient client, Guid workItemId)
    {
        using var response = await client.PostAsJsonAsync("/sessions/start", new { workItemId, plannedSeconds = 1500 });
        return (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("sessionId").GetGuid();
    }

    private static async Task EndAsync(HttpClient client, Guid id, string reason)
    {
        using var response = await client.PostAsJsonAsync($"/sessions/{id}/end", new { reason });
        response.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> ReadAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/work-items/resume");
        return (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("item");
    }
}
