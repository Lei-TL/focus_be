using Application.WorkItemModule.Abstractions;
using Application.WorkItemModule.Contracts;
using Domain.Entities.WorkItemModule;
using Domain.Enums;
namespace Application.WorkItemModule.Services;

public sealed class WorkItemApplicationService(IWorkItemStore store, TimeProvider clock)
{
    public async Task<WorkItemDetail> CreateAsync(CreateWorkItem command, Guid ownerId, CancellationToken ct)
    {
        var item = new WorkItem {
            UserId = ownerId,
            Title = command.Title.Trim(),
            Description = string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim(),
            Type = command.Type,
            Complexity = command.Complexity,
            Deadline = command.Deadline?.ToUniversalTime(),
            Status = WorkItemStatus.Open,
            UserEstimateMinutes = command.UserEstimateMinutes,
            ClosedAt = null
        };
        if (command.DevContext is not null) ApplyContext(item, command.DevContext);
        await store.AddAsync(item, ct);
        return WorkItemDetail.From(item);
    }

    public async Task<PagedResult<WorkItemDetail>> ListAsync(WorkItemFilter filter, Guid ownerId, CancellationToken ct)
    {
        var (items, total) = await store.ListAsync(ownerId, filter, ct);
        return new PagedResult<WorkItemDetail>(
            items.Select(WorkItemDetail.From).ToList(), filter.Page, filter.PageSize, total);
    }

    public async Task<ResumeWorkItem> ResumeAsync(Guid ownerId, CancellationToken ct)
    {
        var item = await store.FindLatestResumableAsync(ownerId, ct);
        return new ResumeWorkItem(item is null ? null : WorkItemDetail.From(item));
    }

    public async Task<WorkItemDetailWithLinks?> GetAsync(Guid ownerId, Guid id, CancellationToken ct)
    {
        var (item, dependsOn) = await store.FindAsync(ownerId, id, ct);
        return item is null ? null : WorkItemDetailWithLinks.From(item, dependsOn);
    }

    public async Task<(UpdateWorkItemOutcome Outcome, WorkItemDetail? Detail)> UpdateAsync(
        UpdateWorkItem command, Guid ownerId, Guid id, CancellationToken ct)
    {
        var expectedVersion = command.DevContext is null ? null : command.ContextVersion;
        if (command.DevContext is not null && expectedVersion is null)
            return (UpdateWorkItemOutcome.ContextConflict, null);
        var (outcome, updated) = await store.UpdateAsync(ownerId, id, expectedVersion, item => {
            if (command.DevContext is not null)
            {
                var previous = WorkItemDevContext.From(item);
                ApplyContext(item, command.DevContext);
                if (previous != WorkItemDevContext.From(item))
                    item.ContextVersion = checked(item.ContextVersion + 1);
            }
            item.Title = command.Title.Trim();
            item.Description = string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim();
            item.Type = command.Type;
            item.Complexity = command.Complexity;
            item.Deadline = command.Deadline?.ToUniversalTime();
            item.UserEstimateMinutes = command.UserEstimateMinutes;
        }, ct);
        return (outcome, updated is null ? null : WorkItemDetail.From(updated));
    }

    private static void ApplyContext(WorkItem item, WorkItemDevContextInput context)
    {
        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        if (context.HasProjectName) item.ProjectName = Clean(context.ProjectName);
        if (context.HasIssueKey) item.IssueKey = Clean(context.IssueKey);
        if (context.HasBranchName) item.BranchName = Clean(context.BranchName);
        if (context.HasFilePath) item.FilePath = Clean(context.FilePath);
        if (context.HasNextAction) item.NextAction = Clean(context.NextAction);
    }

    public async Task<WorkItemDetail?> ChangeStatusAsync(ChangeWorkItemStatus command, Guid ownerId, Guid id, CancellationToken ct)
    {
        var (_, updated) = await store.UpdateAsync(ownerId, id, null, item => {
            if (item.Status == command.Status) return;
            item.Status = command.Status;
            item.ClosedAt = command.Status switch {
                WorkItemStatus.Done => clock.GetUtcNow(),
                WorkItemStatus.Open => null,
                _ => item.ClosedAt
            };
        }, ct);
        return updated is null ? null : WorkItemDetail.From(updated);
    }

    public Task<AddDependencyOutcome> AddDependencyAsync(Guid ownerId, Guid workItemId, Guid dependsOnId, CancellationToken ct) =>
        // Self-link suy ra trực tiếp từ request, không cần transaction.
        workItemId == dependsOnId
            ? Task.FromResult(AddDependencyOutcome.SelfLoop)
            : store.TryAddDependencyAsync(ownerId, workItemId, dependsOnId, ct);

    public Task<RemoveDependencyOutcome> RemoveDependencyAsync(Guid ownerId, Guid workItemId, Guid dependsOnId, CancellationToken ct) =>
        store.TryRemoveDependencyAsync(ownerId, workItemId, dependsOnId, ct);

    public Task<DeleteWorkItemOutcome> DeleteAsync(Guid ownerId, Guid id, CancellationToken ct) =>
        store.TryDeleteAsync(ownerId, id, ct);
}
