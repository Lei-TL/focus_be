using Application.WorkItemModule.Contracts;
using Domain.Entities.WorkItemModule;
namespace Application.WorkItemModule.Abstractions;

public interface IWorkItemStore
{
    Task AddAsync(WorkItem item, CancellationToken ct);
    Task<(IReadOnlyList<WorkItem> Items, int TotalCount)> ListAsync(Guid ownerId,
        WorkItemFilter filter, CancellationToken ct);
    Task<WorkItem?> FindLatestResumableAsync(Guid ownerId, CancellationToken ct);

    // Đúng 2 query hằng số (item + danh sách link id), không N+1.
    Task<(WorkItem? Item, IReadOnlyList<Guid> DependsOnIds)> FindAsync(Guid ownerId, Guid id, CancellationToken ct);
    // Kiểm tra phiên bản ngữ cảnh (nếu có) dưới khóa owner trước khi áp bất kỳ thay đổi nào.
    Task<(UpdateWorkItemOutcome Outcome, WorkItem? Item)> UpdateAsync(Guid ownerId, Guid id,
        int? expectedContextVersion, Action<WorkItem> apply, CancellationToken ct);
    // Khóa row owner, re-check trong transaction, DFS chu trình rồi insert nguyên tử.
    Task<AddDependencyOutcome> TryAddDependencyAsync(Guid ownerId, Guid workItemId, Guid dependsOnId, CancellationToken ct);
    // Cùng cơ chế khóa với add; xóa đúng cạnh có hướng, vắng cạnh vẫn thành công (idempotent).
    Task<RemoveDependencyOutcome> TryRemoveDependencyAsync(Guid ownerId, Guid workItemId, Guid dependsOnId, CancellationToken ct);
    // Hard delete M2: 409 khi item còn bất kỳ phiên nào (M3), giữ item/links; không có phiên giữ hành vi cũ.
    Task<DeleteWorkItemOutcome> TryDeleteAsync(Guid ownerId, Guid id, CancellationToken ct);
}
