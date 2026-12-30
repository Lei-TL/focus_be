using System.Globalization;
using Application.WorkItemModule.Abstractions;
using Application.WorkItemModule.Contracts;
using Domain.Entities.WorkItemModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Infrastructure.WorkItemModule.Persistence;

public sealed class LinkedWorkItemStore(FocusDbContext db) : ILinkedWorkItemStore
{
    public async Task<WorkItemDetail> GetOrImportAsync(Guid ownerId, GitHubIssuePreview issue, CancellationToken ct)
    {
        var externalId = long.Parse(issue.IssueId, CultureInfo.InvariantCulture);
        var sameIssue = db.WorkItems.AsNoTracking().Where(w => w.UserId == ownerId && w.GitHubIssueId == externalId);
        var existing = await sameIssue.SingleOrDefaultAsync(ct);
        if (existing is not null) return WorkItemDetail.From(existing);

        var item = new WorkItem
        {
            UserId = ownerId, GitHubIssueId = externalId, GitHubRepository = issue.Repository, GitHubIssueNumber = issue.Number,
            Title = string.Concat(issue.Title.EnumerateRunes().Take(200)), Type = TaskType.Coding, Complexity = Complexity.M,
            ProjectName = string.Concat(issue.Repository.EnumerateRunes().Take(120)), IssueKey = $"#{issue.Number}"
        };
        db.WorkItems.Add(item);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_work_items_owner_github_issue" })
        {
            db.Entry(item).State = EntityState.Detached;
            return WorkItemDetail.From(await sameIssue.SingleAsync(ct));
        }
        return WorkItemDetail.From(item);
    }

    public Task<WorkItemFocusSummary?> GetSummaryAsync(Guid ownerId, Guid id, CancellationToken ct)
    {
        var ended = db.Sessions.Where(s => s.UserId == ownerId && s.WorkItemId == id &&
            s.EndedAtServer != null && (s.Status == SessionStatus.Completed || s.Status == SessionStatus.Cancelled));
        return db.WorkItems.Where(w => w.Id == id && w.UserId == ownerId)
            .Select(w => new WorkItemFocusSummary(ended.Count(), ended.Where(s => s.Status == SessionStatus.Completed)
                .Sum(s => (long?)s.CreditedSeconds) ?? 0)).SingleOrDefaultAsync(ct);
    }
}
