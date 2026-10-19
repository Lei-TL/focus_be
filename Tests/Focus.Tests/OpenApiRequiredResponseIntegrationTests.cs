using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
namespace Focus.Tests;

// Kiểm chứng mọi khóa 'required' trong contracts/openapi.json luôn có mặt trong
// JSON mà API trả về (kể cả khi giá trị là null). Nếu serializer đổi sang bỏ null
// hoặc DTO thêm property mà không xuất hiện, test này đỏ.
[Trait("Category", "Integration")]
public sealed class OpenApiRequiredResponseIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Password = "Test-Password-123456";

    [Fact]
    public async Task Required_keys_are_present_in_real_responses()
    {
        using var contract = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(ArchitectureTests.FindRoot(), "contracts", "openapi.json")));
        var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");

        using var client = fixture.Factory.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        using (await client.PostAsJsonAsync("/auth/register",
            new { email, password = Password, displayName = "Contract" })) { }

        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var tokens = await ReadAsync(login);
        AssertRequiredPresent(schemas, "TokenPair", tokens);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());

        using var create = await client.PostAsJsonAsync("/work-items",
            new { title = "Contract", type = "Coding", complexity = "S" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var id = (await ReadAsync(create)).GetProperty("id").GetGuid();

        using var detail = await client.GetAsync($"/work-items/{id}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        AssertRequiredPresent(schemas, "WorkItemDetailWithLinks", await ReadAsync(detail));

        using var start = await client.PostAsJsonAsync("/sessions/start", new { workItemId = id });
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        AssertRequiredPresent(schemas, "SessionDetail", await ReadAsync(start));
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static void AssertRequiredPresent(JsonElement schemas, string schemaName, JsonElement body)
    {
        var schema = schemas.GetProperty(schemaName);
        if (!schema.TryGetProperty("required", out var required))
            return;

        foreach (var key in required.EnumerateArray())
        {
            var name = key.GetString()!;
            Assert.True(body.TryGetProperty(name, out _),
                $"{schemaName}.{name} thiếu trong response thật: {body.GetRawText()}");
        }
    }
}
