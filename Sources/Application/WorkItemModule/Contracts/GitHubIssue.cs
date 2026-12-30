using Domain.Entities.WorkItemModule;
namespace Application.WorkItemModule.Contracts;

public sealed record GitHubIssueLink(string Repository, int Number, string Url, string IssueId)
{
    public static GitHubIssueLink? From(WorkItem item) =>
        item.GitHubIssueId is not long id || item.GitHubIssueNumber is not int number || item.GitHubRepository is null
            ? null
            : new(item.GitHubRepository, number, $"https://github.com/{item.GitHubRepository}/issues/{number}",
                id.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

public sealed record GitHubIssuePreview(string Title, string Repository, int Number, string Url, string IssueId);
public sealed record WorkItemFocusSummary(int SessionCount, long CreditedSeconds);
public enum IssueLookupError { InvalidLink, PullRequest, NotPublic, RateLimited, Unavailable }
public sealed class IssueLookupException(IssueLookupError error) : Exception(error.ToString())
{
    public IssueLookupError Error { get; } = error;
}
