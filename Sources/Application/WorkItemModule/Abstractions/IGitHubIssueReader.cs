using Application.WorkItemModule.Contracts;
namespace Application.WorkItemModule.Abstractions;

public interface IGitHubIssueReader
{
    Task<GitHubIssuePreview> ReadAsync(string? url, CancellationToken ct);
}
public interface ILinkedWorkItemStore
{
    Task<WorkItemDetail> GetOrImportAsync(Guid ownerId, GitHubIssuePreview issue, CancellationToken ct);
    Task<WorkItemFocusSummary?> GetSummaryAsync(Guid ownerId, Guid id, CancellationToken ct);
}
