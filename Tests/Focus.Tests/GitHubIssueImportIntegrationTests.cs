using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.UserModule.Contracts;
using Application.WorkItemModule.Abstractions;
using Application.WorkItemModule.Contracts;
using Domain.Entities.SessionModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class GitHubIssueImportIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Url = "https://github.com/demo/focus/issues/7";
    private const string Preview = "/work-items/github/preview?url=";
    private const string Import = "/work-items/github/import";

    [Fact]
    public async Task Import_is_owner_scoped_race_safe_and_two_finished_sessions_share_a_task()
    {
        await using var app = fixture.Factory.WithWebHostBuilder(host => host.ConfigureServices(s =>
        {
            s.RemoveAll<IGitHubIssueReader>();
            s.AddSingleton<IGitHubIssueReader, FixtureIssue>();
        }));
        using var anonymous = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Preview + Uri.EscapeDataString(Url))).StatusCode);
        var (owner, email) = await SignIn(app);
        using var client = owner;
        var preview = await owner.GetFromJsonAsync<GitHubIssuePreview>(Preview + Uri.EscapeDataString(Url));
        Assert.Equal("Tighten review flow", preview!.Title);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        var ownerId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        Assert.False(await db.WorkItems.AnyAsync(w => w.UserId == ownerId));
        using var invalid = await owner.PostAsJsonAsync(Import, new { url = "https://github.com/demo/focus/issues/8" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var tasks = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ImportTask(owner)));
        var task = tasks[0];
        Assert.All(tasks, w => Assert.Equal(task.Id, w.Id));
        Assert.Equal(1, await db.WorkItems.CountAsync(w => w.UserId == ownerId));
        Assert.False(await db.Sessions.AnyAsync(s => s.UserId == ownerId));
        Assert.Equal("demo/focus", task.GithubIssue!.Repository);

        var (otherClient, _) = await SignIn(app);
        using var other = otherClient;
        var otherTask = await ImportTask(other);
        Assert.NotEqual(task.Id, otherTask.Id);
        var path = $"/work-items/{task.Id}/focus-summary";
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(new WorkItemFocusSummary(0, 0), await owner.GetFromJsonAsync<WorkItemFocusSummary>(path));
        var now = DateTimeOffset.UtcNow;
        foreach (var credited in new[] { 120, 75 })
            db.Sessions.Add(new Session { WorkItemId = task.Id, UserId = ownerId, StartedAtServer = now.AddMinutes(-10),
                EndedAtServer = now, PlannedSeconds = 1500, GrossSeconds = 600, EffectiveSeconds = 510,
                CreditedSeconds = credited, Status = SessionStatus.Completed });
        db.Sessions.Add(new Session { WorkItemId = task.Id, UserId = ownerId, StartedAtServer = now, PlannedSeconds = 1500 });
        await db.SaveChangesAsync();
        Assert.Equal(task.Id, (await ImportTask(owner)).Id);
        Assert.Equal(new WorkItemFocusSummary(2, 195), await owner.GetFromJsonAsync<WorkItemFocusSummary>(path));
        Assert.Equal(new WorkItemFocusSummary(0, 0), await other.GetFromJsonAsync<WorkItemFocusSummary>($"/work-items/{otherTask.Id}/focus-summary"));
        var detail = await owner.GetFromJsonAsync<JsonElement>($"/work-items/{task.Id}");
        Assert.Equal("987654321", detail.GetProperty("githubIssue").GetProperty("issueId").GetString());
    }

    private static async Task<WorkItemDetail> ImportTask(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(Import, new { url = Url });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WorkItemDetail>())!;
    }

    private static async Task<(HttpClient, string)> SignIn(WebApplicationFactory<WebApis.Program> app)
    {
        var client = app.CreateClient();
        var email = Guid.NewGuid().ToString("N") + "@example.test";
        const string password = "Test-Password-123456";
        using var signup = await client.PostAsJsonAsync("/auth/register", new { email, password, displayName = "Issue test" });
        signup.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/auth/login", new { email, password });
        var tokens = await login.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<TokenPair>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens!.AccessToken);
        return (client, email);
    }

    private sealed class FixtureIssue : IGitHubIssueReader
    {
        public Task<GitHubIssuePreview> ReadAsync(string? url, CancellationToken ct) =>
            url == Url ? Task.FromResult(new GitHubIssuePreview("Tighten review flow", "demo/focus", 7, Url, "987654321"))
            : throw new IssueLookupException(IssueLookupError.PullRequest);
    }
}
