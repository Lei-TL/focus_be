using Application.WorkItemModule.Abstractions;
using Application.WorkItemModule.Contracts;
using Application.WorkItemModule.Services;
using Domain.Entities.WorkItemModule;
using Domain.Entities.MonthlyTreeModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
namespace Infrastructure.WorkItemModule.Persistence;

public sealed class WorkItemStore(FocusDbContext db) : IWorkItemStore
{
    public async Task AddAsync(WorkItem item, CancellationToken ct)
    {
        db.WorkItems.Add(item);
        await db.SaveChangesAsync(ct);
    }

    public async Task<(IReadOnlyList<WorkItem> Items, int TotalCount)> ListAsync(Guid ownerId,
        WorkItemFilter filter, CancellationToken ct)
    {
        var query = db.WorkItems.AsNoTracking().Where(x => x.UserId == ownerId);
        if (filter.Status.HasValue) query = query.Where(x => x.Status == filter.Status.Value);
        if (filter.Type.HasValue) query = query.Where(x => x.Type == filter.Type.Value);
        if (filter.Q is not null)
        {
            var pattern = $"%{EscapePattern(filter.Q)}%";
            query = query.Where(x => EF.Functions.ILike(x.Title, pattern, @"\") ||
                (x.IssueKey != null && EF.Functions.ILike(x.IssueKey, pattern, @"\")));
        }
        if (filter.ProjectName is not null)
        {
            var project = EscapePattern(filter.ProjectName);
            query = query.Where(x => x.ProjectName != null && EF.Functions.ILike(x.ProjectName, project, @"\"));
        }
        var total = await query.CountAsync(ct);
        // Offset tính bằng Int64: page lớn nhân pageSize có thể tràn Int32
        // (âm → lỗi OFFSET của PostgreSQL, wrap 0 → lặp trang đầu).
        // Vượt tổng số bản ghi thì trả rỗng trước khi ép về Int32 cho Skip.
        long offset = (long)(filter.Page - 1) * filter.PageSize;
        if (offset > total) return ([], total);
        var items = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((int)offset).Take(filter.PageSize).ToListAsync(ct);
        return (items, total);
    }

    public Task<WorkItem?> FindLatestResumableAsync(Guid ownerId, CancellationToken ct) =>
        db.Sessions.AsNoTracking()
            .Where(s => s.UserId == ownerId && s.Status == SessionStatus.Completed && s.EndedAtServer != null &&
                s.WorkItem.UserId == ownerId && s.WorkItem.Status == WorkItemStatus.Open)
            .OrderByDescending(s => s.EndedAtServer)
            .ThenByDescending(s => s.Id)
            .Select(s => s.WorkItem)
            .FirstOrDefaultAsync(ct);

    private static string EscapePattern(string value) =>
        value.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");

    public async Task<(WorkItem? Item, IReadOnlyList<Guid> DependsOnIds)> FindAsync(Guid ownerId, Guid id, CancellationToken ct)
    {
        var item = await db.WorkItems.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.UserId == ownerId, ct);
        if (item is null) return (null, []);
        // Phòng thủ sâu: scope links theo owner qua join, không chỉ dựa vào
        // giả định M2_06 bảo đảm link cùng owner.
        var dependsOn = await db.WorkItemLinks.AsNoTracking()
            .Where(x => x.WorkItemId == id && x.WorkItem.UserId == ownerId)
            .OrderBy(x => x.DependsOnWorkItemId)
            .Select(x => x.DependsOnWorkItemId).ToListAsync(ct);
        return (item, dependsOn);
    }

    public async Task<(UpdateWorkItemOutcome Outcome, WorkItem? Item)> UpdateAsync(
        Guid ownerId, Guid id, int? expectedContextVersion, Action<WorkItem> apply, CancellationToken ct)
    {
        // Serialize status/type changes with start and scoring's owner-first lock.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var owner = await db.Users.FromSql($"SELECT * FROM users WHERE id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (owner is null) return (UpdateWorkItemOutcome.NotFound, null);
        var item = await db.WorkItems.SingleOrDefaultAsync(x => x.Id == id && x.UserId == ownerId, ct);
        if (item is null) return (UpdateWorkItemOutcome.NotFound, null);
        if (expectedContextVersion.HasValue && item.ContextVersion != expectedContextVersion.Value)
            return (UpdateWorkItemOutcome.ContextConflict, null);
        await db.Database.ExecuteSqlRawAsync("SELECT set_config('focus.monthly_tree_writer', '1', true)", ct);
        var previousStatus = item.Status;
        apply(item);
        if (previousStatus != WorkItemStatus.Done && item.Status == WorkItemStatus.Done)
        {
            await db.Sessions.Where(s => s.UserId == ownerId && s.WorkItemId == id &&
                    s.Status != SessionStatus.Active && s.ScoringLocalDate != null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.TreeBranchAttached, true), ct);
        }
        db.ChangeTracker.DetectChanges();
        if (db.Entry(item).State == EntityState.Modified)
        {
            var dates = await db.Sessions.AsNoTracking().Where(s => s.UserId == ownerId && s.WorkItemId == id && s.ScoringLocalDate != null)
                .Select(s => s.ScoringLocalDate!.Value).Distinct().ToListAsync(ct);
            var months = dates.Select(d => new DateOnly(d.Year, d.Month, 1)).Distinct().ToArray();
            var trees = await db.MonthlyTrees.Where(t => t.UserId == ownerId && months.Contains(t.Month)).ToListAsync(ct);
            foreach (var month in months)
            {
                var tree = trees.SingleOrDefault(t => t.Month == month);
                if (tree is null)
                {
                    tree = new MonthlyTree { UserId = ownerId, Month = month, Seed = owner.Seed };
                    db.MonthlyTrees.Add(tree);
                }
                tree.Revision = checked(tree.Revision + 1);
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (UpdateWorkItemOutcome.Updated, item);
    }

    public async Task<AddDependencyOutcome> TryAddDependencyAsync(Guid ownerId, Guid workItemId, Guid dependsOnId, CancellationToken ct)
    {
        // Serialize mọi thay đổi graph của cùng owner bằng khóa row users.
        // Owner khác không chặn nhau; thứ tự khóa cố định nên M2_07/08 dùng
        // chung cơ chế này không gây deadlock.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var owner = await db.Users
            .FromSql($"SELECT * FROM users WHERE id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (owner is null) return AddDependencyOutcome.ItemNotFound;

        var ownedIds = await db.WorkItems.AsNoTracking()
            .Where(x => x.UserId == ownerId && (x.Id == workItemId || x.Id == dependsOnId))
            .Select(x => x.Id).ToListAsync(ct);
        if (!ownedIds.Contains(workItemId) || !ownedIds.Contains(dependsOnId))
            return AddDependencyOutcome.ItemNotFound;

        var edges = (await db.WorkItemLinks.AsNoTracking()
            .Where(x => x.WorkItem.UserId == ownerId)
            .Select(x => new { x.WorkItemId, x.DependsOnWorkItemId }).ToListAsync(ct))
            .Select(x => (x.WorkItemId, x.DependsOnWorkItemId)).ToList();
        // Thêm A→B tạo vòng khi từ B đã tới được A theo chiều phụ thuộc.
        if (WorkItemGraph.HasPath(edges, dependsOnId, workItemId))
            return AddDependencyOutcome.Cycle;

        db.WorkItemLinks.Add(new WorkItemLink { WorkItemId = workItemId, DependsOnWorkItemId = dependsOnId });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return AddDependencyOutcome.Duplicate;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            return AddDependencyOutcome.ItemNotFound;
        }
        await tx.CommitAsync(ct);
        return AddDependencyOutcome.Added;
    }

    public async Task<RemoveDependencyOutcome> TryRemoveDependencyAsync(Guid ownerId, Guid workItemId, Guid dependsOnId, CancellationToken ct)
    {
        // Cùng thứ tự khóa với add (row users trước) để add/remove đồng thời không deadlock.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var owner = await db.Users
            .FromSql($"SELECT * FROM users WHERE id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (owner is null) return RemoveDependencyOutcome.ItemNotFound;

        var ownedIds = await db.WorkItems.AsNoTracking()
            .Where(x => x.UserId == ownerId && (x.Id == workItemId || x.Id == dependsOnId))
            .Select(x => x.Id).ToListAsync(ct);
        if (!ownedIds.Contains(workItemId) || !ownedIds.Contains(dependsOnId))
            return RemoveDependencyOutcome.ItemNotFound;

        await db.WorkItemLinks
            .Where(x => x.WorkItemId == workItemId && x.DependsOnWorkItemId == dependsOnId)
            .ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return RemoveDependencyOutcome.Removed;
    }

    public async Task<DeleteWorkItemOutcome> TryDeleteAsync(Guid ownerId, Guid id, CancellationToken ct)
    {
        // Cùng thứ tự khóa với add/remove link và start session. Check phiên
        // trước khi xóa links để 409 giữ nguyên item/links.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var owner = await db.Users
            .FromSql($"SELECT * FROM users WHERE id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (owner is null) return DeleteWorkItemOutcome.NotFound;

        var item = await db.WorkItems
            .SingleOrDefaultAsync(x => x.Id == id && x.UserId == ownerId, ct);
        if (item is null) return DeleteWorkItemOutcome.NotFound;
        if (await db.Sessions.AsNoTracking().AnyAsync(x => x.WorkItemId == id, ct))
            return DeleteWorkItemOutcome.HasSessions;

        await db.WorkItemLinks
            .Where(x => x.WorkItemId == id || x.DependsOnWorkItemId == id)
            .ExecuteDeleteAsync(ct);
        db.WorkItems.Remove(item);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return DeleteWorkItemOutcome.Deleted;
    }
}
