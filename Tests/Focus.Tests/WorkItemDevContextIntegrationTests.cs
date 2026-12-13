using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class WorkItemDevContextIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task SearchBeforePagingAndOwnerScope()
    {
        using var owner = await AuthenticatedClientAsync();
        using var other = await AuthenticatedClientAsync();
        var context = new { issueKey = "FOC-125", projectName = "Focus_BE" };
        var target = await CreateAsync(owner, "Sửa lỗi 100%", context);
        await CreateAsync(owner, "Sửa lỗi 1000", new { issueKey = "FOC-126", projectName = "FocusXBE" });
        await CreateAsync(other, "Sửa lỗi 100%", context);

        var second = await owner.GetFromJsonAsync<JsonElement>("/work-items?page=2&pageSize=1");
        var id = target.GetProperty("id").GetGuid();
        Assert.Equal(id, second.GetProperty("items")[0].GetProperty("id").GetGuid());
        foreach (var query in new[] { "q=%20foc-125%20", "q=100%25", "q=Sửa&projectName=focus_be", "projectName=focus_be" })
        {
            var page = await owner.GetFromJsonAsync<JsonElement>($"/work-items?pageSize=1&status=Open&type=Coding&{query}");
            Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
            var result = Assert.Single(page.GetProperty("items").EnumerateArray());
            Assert.Equal(id, result.GetProperty("id").GetGuid());
            Assert.Equal("FOC-125", result.GetProperty("devContext").GetProperty("issueKey").GetString());
            Assert.Equal(0, result.GetProperty("contextVersion").GetInt32());
        }
        var filtered = await owner.GetFromJsonAsync<JsonElement>("/work-items?q=125&status=Done");
        Assert.Equal(0, filtered.GetProperty("totalCount").GetInt32());
        var all = await owner.GetFromJsonAsync<JsonElement>("/work-items?q=%20&projectName=%20");
        Assert.Equal(2, all.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task LegacyUpdateKeepsContext()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateAsync(client, "Ban đầu", new
        {
            projectName = "  Dự án  ", issueKey = "FOC-125", branchName = "fix/FOC-125",
            filePath = @"src\thư mục/Api.cs", nextAction = "  Viết kiểm thử  "
        });
        var path = $"/work-items/{item.GetProperty("id").GetGuid()}";
        using var edit = await client.PutAsJsonAsync(path, new { title = "Đã sửa", type = "Coding", complexity = "M" });
        using var close = await client.PatchAsJsonAsync($"{path}/status", new { status = "Done" });
        var detail = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("Đã sửa", detail.GetProperty("title").GetString());
        Assert.Equal("Done", detail.GetProperty("status").GetString());
        foreach (var body in new[] { item, await ReadAsync(edit), await ReadAsync(close), detail })
        {
            Assert.Equal(0, body.GetProperty("contextVersion").GetInt32());
            var context = body.GetProperty("devContext");
            Assert.Equal("Dự án", context.GetProperty("projectName").GetString());
            Assert.Equal("FOC-125", context.GetProperty("issueKey").GetString());
            Assert.Equal("fix/FOC-125", context.GetProperty("branchName").GetString());
            Assert.Equal(@"src\thư mục/Api.cs", context.GetProperty("filePath").GetString());
            Assert.Equal("Viết kiểm thử", context.GetProperty("nextAction").GetString());
        }
    }

    [Fact]
    public async Task Explicit_clears_keep_omitted_fields_and_only_changes_advance_version()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateAsync(client, "A", new { projectName = "P", issueKey = "I", nextAction = "N" });
        var path = $"/work-items/{item.GetProperty("id").GetGuid()}";
        var changes = new { issueKey = (string?)null, nextAction = "   ", filePath = "  src/First.cs " };
        foreach (var version in new[] { 0, 1 })
        {
            using var edit = await client.PutAsJsonAsync(path, Update("B", version, changes));
            var body = await ReadAsync(edit);
            Assert.Equal(1, body.GetProperty("contextVersion").GetInt32());
            var context = body.GetProperty("devContext");
            Assert.Equal("P", context.GetProperty("projectName").GetString());
            Assert.Equal(JsonValueKind.Null, context.GetProperty("issueKey").ValueKind);
            Assert.Equal(JsonValueKind.Null, context.GetProperty("nextAction").ValueKind);
            Assert.Equal("src/First.cs", context.GetProperty("filePath").GetString());
        }
        using var clear = await client.PutAsJsonAsync(path, Update("C", 1, new { projectName = "", filePath = "" }));
        var detail = await ReadAsync(clear);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("devContext").ValueKind);
        Assert.Equal(2, detail.GetProperty("contextVersion").GetInt32());
    }

    [Fact]
    public async Task Stale_version_is_atomic_and_cannot_reveal_another_owners_context()
    {
        using var client = await AuthenticatedClientAsync();
        using var other = await AuthenticatedClientAsync();
        var item = await CreateAsync(client, "Original", null);
        var path = $"/work-items/{item.GetProperty("id").GetGuid()}";
        var change = new { nextAction = "Changed" };
        using var missing = await client.PutAsJsonAsync(path,
            new { title = "Missing", type = "Coding", complexity = "S", devContext = change });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var negative = await client.PutAsJsonAsync(path, Update("Negative", -1, change));
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        using var foreign = await other.PutAsJsonAsync(path, Update("Private", 9, change));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var stale = await client.PutAsJsonAsync(path, Update("Stale", 9, change));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var detail = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("Original", detail.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("devContext").ValueKind);
        Assert.Equal(0, detail.GetProperty("contextVersion").GetInt32());
    }

    [Fact]
    public async Task Concurrent_context_writes_with_one_version_have_one_winner()
    {
        using var client = await AuthenticatedClientAsync();
        var item = await CreateAsync(client, "Original", null);
        var path = $"/work-items/{item.GetProperty("id").GetGuid()}";
        var writes = await Task.WhenAll(
            client.PutAsJsonAsync(path, Update("First", 0, new { nextAction = "First" })),
            client.PutAsJsonAsync(path, Update("Second", 0, new { nextAction = "Second" })));
        using var winner = Assert.Single(writes, r => r.StatusCode == HttpStatusCode.OK);
        using var loser = Assert.Single(writes, r => r.StatusCode == HttpStatusCode.Conflict);
        var title = (await ReadAsync(winner)).GetProperty("title").GetString();
        var detail = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(title, detail.GetProperty("title").GetString());
        Assert.Equal(title, detail.GetProperty("devContext").GetProperty("nextAction").GetString());
        Assert.Equal(1, detail.GetProperty("contextVersion").GetInt32());
    }

    [Fact]
    public async Task Context_limits_apply_on_create_and_update()
    {
        using var client = await AuthenticatedClientAsync();
        var limits = new Dictionary<string, int>
        {
            ["projectName"] = 120, ["issueKey"] = 64, ["branchName"] = 255, ["filePath"] = 512, ["nextAction"] = 500
        };
        var item = await CreateAsync(client, "Allowed", limits.ToDictionary(p => p.Key, p => new string('a', p.Value)));
        var path = $"/work-items/{item.GetProperty("id").GetGuid()}";
        foreach (var (field, length) in limits)
        {
            var devContext = new Dictionary<string, string> { [field] = new string('a', length + 1) };
            using var create = await client.PostAsJsonAsync("/work-items",
                new { title = "Invalid", type = "Coding", complexity = "S", devContext });
            using var update = await client.PutAsJsonAsync(path, Update("Invalid", 0, devContext));
            Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, update.StatusCode);
        }
        var detail = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("Allowed", detail.GetProperty("title").GetString());
    }

    private static object Update(string title, int contextVersion, object devContext) =>
        new { title, type = "Coding", complexity = "S", contextVersion, devContext };

    private static async Task<JsonElement> CreateAsync(HttpClient client, string title, object? devContext)
    {
        using var response = await client.PostAsJsonAsync("/work-items", new { title, type = "Coding", complexity = "S", devContext });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadAsync(response);
    }

    private static Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();

    private async Task<HttpClient> AuthenticatedClientAsync()
    {
        var client = fixture.Factory.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        const string password = "Test-Password-123456";
        using var registered = await client.PostAsJsonAsync("/auth/register", new { email, password, displayName = "Dev" });
        registered.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password });
        var pair = await login.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<Application.UserModule.Contracts.TokenPair>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pair!.AccessToken);
        return client;
    }
}
