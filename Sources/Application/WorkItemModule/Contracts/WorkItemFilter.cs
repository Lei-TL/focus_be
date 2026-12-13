using Domain.Enums;
namespace Application.WorkItemModule.Contracts;

public sealed record WorkItemFilter(WorkItemStatus? Status, TaskType? Type, int Page, int PageSize,
    string? Q = null, string? ProjectName = null)
{
    // Validator HTTP đã chứng minh tên enum nên Parse an toàn.
    public static WorkItemFilter FromRaw(string? status, string? type, int page, int pageSize,
        string? q = null, string? projectName = null) => new(
        status is null ? null : Enum.Parse<WorkItemStatus>(status),
        type is null ? null : Enum.Parse<TaskType>(type), page, pageSize,
        string.IsNullOrWhiteSpace(q) ? null : q.Trim(),
        string.IsNullOrWhiteSpace(projectName) ? null : projectName.Trim());
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);
