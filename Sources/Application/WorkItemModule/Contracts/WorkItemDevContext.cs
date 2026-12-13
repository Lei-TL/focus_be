using Domain.Entities.WorkItemModule;
namespace Application.WorkItemModule.Contracts;

public sealed record WorkItemDevContext(string? ProjectName, string? IssueKey, string? BranchName,
    string? FilePath, string? NextAction)
{
    public static WorkItemDevContext? From(WorkItem item) =>
        item.ProjectName is null && item.IssueKey is null && item.BranchName is null &&
        item.FilePath is null && item.NextAction is null
            ? null
            : new(item.ProjectName, item.IssueKey, item.BranchName, item.FilePath, item.NextAction);
}

// Không gửi trường thì giữ nguyên. Gửi null hoặc chuỗi trắng thì xóa trường đó.
public sealed class WorkItemDevContextInput
{
    public string? ProjectName { get; init { field = value; HasProjectName = true; } }
    public string? IssueKey { get; init { field = value; HasIssueKey = true; } }
    public string? BranchName { get; init { field = value; HasBranchName = true; } }
    public string? FilePath { get; init { field = value; HasFilePath = true; } }
    public string? NextAction { get; init { field = value; HasNextAction = true; } }

    internal bool HasProjectName { get; private init; }
    internal bool HasIssueKey { get; private init; }
    internal bool HasBranchName { get; private init; }
    internal bool HasFilePath { get; private init; }
    internal bool HasNextAction { get; private init; }
}
