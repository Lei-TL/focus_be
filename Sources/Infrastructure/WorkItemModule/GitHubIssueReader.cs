using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Application.WorkItemModule.Abstractions;
using Application.WorkItemModule.Contracts;
using Microsoft.Extensions.Caching.Memory;

namespace Infrastructure.WorkItemModule;

public sealed class GitHubIssueReader(IHttpClientFactory factory) : IGitHubIssueReader, IDisposable
{
    public const string ClientName = "PublicGitHubIssues";
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 256 });
    private static readonly Regex Link = new(
        @"\Ahttps://github\.com/(?<owner>[a-z0-9](?:[a-z0-9-]{0,37}[a-z0-9])?)/(?<repo>[a-z0-9_.-]{1,100})/issues/(?<num>[1-9][0-9]{0,9})/?(?:[?#][^\s\\]*)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public async Task<GitHubIssuePreview> ReadAsync(string? url, CancellationToken ct)
    {
        var (repository, number) = Parse(url);
        var cacheKey = $"{repository.ToLowerInvariant()}/{number}";
        if (cache.TryGetValue<GitHubIssuePreview>(cacheKey, out var cached) && cached is not null) return cached;

        using var client = factory.CreateClient(ClientName);
        try
        {
            using var response = await client.GetAsync($"repos/{repository}/issues/{number}", ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                throw new IssueLookupException(IssueLookupError.NotPublic);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new IssueLookupException(IssueLookupError.RateLimited);
            if (!response.IsSuccessStatusCode)
                throw new IssueLookupException(IssueLookupError.Unavailable);

            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            var data = doc.RootElement;
            if (data.ValueKind != JsonValueKind.Object) throw new IssueLookupException(IssueLookupError.Unavailable);
            if (data.TryGetProperty("pull_request", out _)) throw new IssueLookupException(IssueLookupError.PullRequest);
            if (!data.TryGetProperty("id", out var rawId) || rawId.ValueKind != JsonValueKind.Number || !rawId.TryGetInt64(out var id) || id <= 0 ||
                !data.TryGetProperty("number", out var rawNumber) || rawNumber.ValueKind != JsonValueKind.Number || !rawNumber.TryGetInt32(out var actualNumber) || actualNumber != number ||
                !data.TryGetProperty("title", out var rawTitle) || rawTitle.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(rawTitle.GetString()) ||
                !data.TryGetProperty("html_url", out var rawUrl) || rawUrl.ValueKind != JsonValueKind.String)
                throw new IssueLookupException(IssueLookupError.Unavailable);

            (string canonicalRepo, int canonicalNumber) address;
            try { address = Parse(rawUrl.GetString()); }
            catch (IssueLookupException) { throw new IssueLookupException(IssueLookupError.Unavailable); }
            if (address.canonicalNumber != number || !address.canonicalRepo.Equals(repository, StringComparison.OrdinalIgnoreCase))
                throw new IssueLookupException(IssueLookupError.Unavailable);
            var result = new GitHubIssuePreview(rawTitle.GetString()!.Trim(), address.canonicalRepo, number,
                $"https://github.com/{address.canonicalRepo}/issues/{number}", id.ToString(CultureInfo.InvariantCulture));
            cache.Set(cacheKey, result, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2), Size = 1 });
            return result;
        }
        catch (HttpRequestException) { throw new IssueLookupException(IssueLookupError.Unavailable); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IssueLookupException(IssueLookupError.Unavailable); }
        catch (JsonException) { throw new IssueLookupException(IssueLookupError.Unavailable); }
    }

    private static (string Repository, int Number) Parse(string? input)
    {
        if (input is null || input.Length > 2048) throw new IssueLookupException(IssueLookupError.InvalidLink);
        var match = Link.Match(input.Trim());
        if (!match.Success || match.Groups["repo"].Value is "." or ".." ||
            !int.TryParse(match.Groups["num"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            throw new IssueLookupException(IssueLookupError.InvalidLink);
        return ($"{match.Groups["owner"].Value}/{match.Groups["repo"].Value}", number);
    }

    public void Dispose() => cache.Dispose();
}
