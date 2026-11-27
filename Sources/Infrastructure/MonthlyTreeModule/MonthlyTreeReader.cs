using System.Data;
using System.Globalization;
using Application.MonthlyTreeModule.Abstractions;
using Application.MonthlyTreeModule.Contracts;
using Domain.Entities.MonthlyTreeModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.MonthlyTreeModule;

public sealed class MonthlyTreeReader(FocusDbContext db, TimeProvider clock) : IMonthlyTreeReader
{
    public async Task<TreeMonthSnapshot?> GetAsync(Guid ownerId, DateOnly month, CancellationToken ct)
    {
        // Materialize the month's identity once. All writers acquire the owner lock
        // first, so concurrent first views/end/close cannot choose different seeds.
        // This small transaction precedes the repeatable-read snapshot; every GET
        // afterwards is read-only and does not increment the revision.
        if (!await db.MonthlyTrees.AsNoTracking().AnyAsync(t => t.UserId == ownerId && t.Month == month, ct))
        {
            await using var initTx = await db.Database.BeginTransactionAsync(ct);
            var owner = await db.Users.FromSql($"SELECT * FROM users WHERE id = {ownerId} FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(ct);
            if (owner is null) return null;
            if (!await db.MonthlyTrees.AsNoTracking().AnyAsync(t => t.UserId == ownerId && t.Month == month, ct))
            {
                var identity = new MonthlyTree { UserId = ownerId, Month = month, Seed = owner.Seed };
                db.MonthlyTrees.Add(identity);
                await db.SaveChangesAsync(ct);
                db.Entry(identity).State = EntityState.Detached;
            }
            await initTx.CommitAsync(ct);
        }
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == ownerId, ct);
        if (user is null) return null;
        var tree = await db.MonthlyTrees.AsNoTracking().SingleOrDefaultAsync(t => t.UserId == ownerId && t.Month == month, ct);
        var lastDay = new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(),
            TimeZoneInfo.FindSystemTimeZoneById(user.TimeZoneId)).DateTime);
        var asOf = today < lastDay ? today : lastDay;
        var unknownMonthCount = await db.Sessions.AsNoTracking()
            .CountAsync(s => s.UserId == ownerId && s.Status != SessionStatus.Active && s.ScoringLocalDate == null, ct);
        var rows = await db.Sessions.AsNoTracking().Where(s => s.UserId == ownerId &&
                s.ScoringLocalDate >= month && s.ScoringLocalDate <= lastDay && s.Status != SessionStatus.Active)
            .OrderBy(s => s.ScoringLocalDate).ThenBy(s => s.Id)
            .Select(s => new { s.Id, s.WorkItemId, s.WorkItem.Title, s.ScoringLocalDate,
                s.Status, s.ScoringStatus, s.QualityScore, s.GrossSeconds, s.EffectiveSeconds, s.CreditedSeconds,
                s.GrowthDelta, s.TreeIsValid, s.TreeTaskType, s.TreeBranchAttached, s.ScoringFlags })
            .ToListAsync(ct);
        // An unknown historical date/validity means even a streak of zero cannot be asserted.
        var streakIncomplete = unknownMonthCount > 0 || await db.Sessions.AsNoTracking()
            .AnyAsync(s => s.UserId == ownerId && s.Status != SessionStatus.Active &&
                s.ScoringLocalDate <= lastDay && s.TreeIsValid == null, ct);
        int? streak = null;
        if (!streakIncomplete)
        {
            var days = (await db.Sessions.AsNoTracking().Where(s => s.UserId == ownerId &&
                s.TreeIsValid == true && s.ScoringLocalDate <= lastDay)
                .Select(s => s.ScoringLocalDate!.Value).Distinct().ToListAsync(ct)).ToHashSet();
            var last = days.Where(d => d >= month && d <= lastDay).OrderDescending().Cast<DateOnly?>().FirstOrDefault();
            streak = 0;
            while (last is { } day && days.Contains(day))
            {
                streak++;
                last = day == DateOnly.MinValue ? null : day.AddDays(-1);
            }
        }
        var items = rows.GroupBy(s => new { s.WorkItemId, s.Title }).OrderBy(g => g.Key.WorkItemId)
            .Select(g => new TreeWorkItem(g.Key.WorkItemId, g.Key.Title, g.Select(s => new TreeSession(
                s.Id, s.ScoringLocalDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                s.Status == SessionStatus.Cancelled ? "cancelled" : s.TreeIsValid == true ? "valid" :
                    s.TreeIsValid == false ? "invalid" : "unknown",
                s.TreeBranchAttached == true ? "branch" : s.TreeBranchAttached == false ? "pending" : "unknown",
                s.ScoringStatus == ScoringStatus.Scored ? s.QualityScore : null,
                s.GrossSeconds, s.EffectiveSeconds, s.CreditedSeconds,
                s.ScoringStatus == ScoringStatus.Scored ? s.GrowthDelta : null,
                s.TreeTaskType?.ToString(), Enum.GetValues<ScoringFlags>()
                    .Where(f => f != ScoringFlags.None && s.ScoringFlags.HasFlag(f)).Select(f => f.ToString()).ToArray()
            )).ToArray())).ToArray();
        var partial = unknownMonthCount > 0 || rows.Any(s => s.TreeIsValid == null || s.TreeTaskType == null || s.TreeBranchAttached == null);
        var total = 0d;
        var creditOverflow = false;
        foreach (var row in rows.Where(s => s.ScoringStatus == ScoringStatus.Scored))
        {
            total += row.GrowthDelta;
            if (!double.IsFinite(total))
            {
                creditOverflow = true;
                break;
            }
        }
        partial |= creditOverflow;
        await tx.CommitAsync(ct);
        return new TreeMonthSnapshot(month.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            (tree?.Seed ?? user.Seed).ToString(CultureInfo.InvariantCulture), tree?.RulesVersion ?? 1,
            (tree?.Revision ?? 0).ToString(CultureInfo.InvariantCulture), partial, unknownMonthCount,
            creditOverflow ? null : total, creditOverflow, streak, streakIncomplete, items);
    }
}
