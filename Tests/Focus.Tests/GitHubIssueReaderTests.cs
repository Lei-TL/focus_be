using System.Net;
using System.Text;
using System.Text.Json;
using Application.WorkItemModule.Contracts;
using Infrastructure.WorkItemModule;
using Xunit;
namespace Focus.Tests;

public sealed class GitHubIssueReaderTests
{
    [Theory]
    [InlineData("http://github.com/a/r/issues/1")]
    [InlineData("https://github.com.example.com/a/r/issues/1")]
    [InlineData("https://name@github.com/a/r/issues/1")]
    [InlineData("https://github.com/a/r/pull/1")]
    [InlineData("https://github.com/a/%2e%2e/issues/1")]
    [InlineData("https://github.com/a/../issues/1")]
    [InlineData("https://github.com/a/r/issues/000")]
    public async Task Invalid_urls_never_contact_a_host(string url)
    {
        var factory = new StubFactory((_, _) => throw new Exception("No HTTP request expected"));
        using var reader = new GitHubIssueReader(factory);
        var ex = await Assert.ThrowsAsync<IssueLookupException>(() => reader.ReadAsync(url, default));
        Assert.Equal(IssueLookupError.InvalidLink, ex.Error);
        Assert.Equal(0, factory.Count);
    }

    [Fact]
    public async Task Normalizes_fragment_case_and_slash_without_forwarding_user_headers()
    {
        var factory = new StubFactory((req, _) =>
        {
            Assert.Equal("api.github.com", req.RequestUri!.Host);
            Assert.Equal("/repos/Org/Repo/issues/8", req.RequestUri.PathAndQuery);
            Assert.Null(req.Headers.Authorization);
            return Json(new { id = 3858700000L, number = 8, title = "  Improve cycle  ", html_url = "https://github.com/Org/Repo/issues/8" });
        });
        using var reader = new GitHubIssueReader(factory);
        var first = await reader.ReadAsync("https://github.com/Org/Repo/issues/8/?ref=ignore#issuecomment-12", default);
        var second = await reader.ReadAsync("https://GitHub.com/org/repo/issues/8", default);
        Assert.Equal(first, second);
        Assert.Equal("3858700000", first.IssueId);
        Assert.Equal("Improve cycle", first.Title);
        Assert.Equal("https://github.com/Org/Repo/issues/8", first.Url);
        Assert.Equal(1, factory.Count);
    }

    [Theory]
    [InlineData(404, IssueLookupError.NotPublic)]
    [InlineData(429, IssueLookupError.RateLimited)]
    [InlineData(301, IssueLookupError.Unavailable)]
    [InlineData(502, IssueLookupError.Unavailable)]
    public async Task Maps_upstream_failures(int status, IssueLookupError expected)
    {
        using var reader = new GitHubIssueReader(new StubFactory((_, _) => new((HttpStatusCode)status)));
        var ex = await Assert.ThrowsAsync<IssueLookupException>(() => reader.ReadAsync("https://github.com/x/y/issues/1", default));
        Assert.Equal(expected, ex.Error);
    }

    [Fact]
    public async Task Rejects_pull_request_even_if_issues_path_was_pasted()
    {
        using var reader = new GitHubIssueReader(new StubFactory((_, _) => Json(new { pull_request = new { } })));
        var ex = await Assert.ThrowsAsync<IssueLookupException>(() => reader.ReadAsync("https://github.com/x/y/issues/1", default));
        Assert.Equal(IssueLookupError.PullRequest, ex.Error);
    }

    private static HttpResponseMessage Json(object data) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json") };

    private sealed class StubFactory(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> handle) : IHttpClientFactory
    {
        public int Count { get; private set; }
        public HttpClient CreateClient(string name) => new(new Handler((request, token) =>
            { Count++; return handle(request, token); })) { BaseAddress = new Uri("https://api.github.com/") };
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(handle(request, ct));
    }
}
