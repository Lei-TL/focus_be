using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Application.MonthlyTreeModule.Abstractions;
using Application.MonthlyTreeModule.Contracts;
using Application.SessionModule.Contracts;
using Domain.Entities.MonthlyTreeModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastructure.MonthlyTreeModule;

public sealed class MonthlyTreeReader(FocusDbContext db, TimeProvider clock) : IMonthlyTreeReader
{
    // Limits only GET-created, empty identities. Existing/evidenced months remain readable.
    private const int MaxEmptyMonthIdentities = 2400;
    private sealed record PageCursor(Guid Owner, string Month, string AsOf, long Generation,
        string LastDate, Guid LastId, int PageSize, string? Cluster);
    private sealed record SnapshotCursor(Guid Owner, string Month, string AsOf, long Generation);

    public async Task<TreeMonthSnapshot?> GetAsync(Guid ownerId, DateOnly month, int pageSize, string? cursor,
        string? cluster, string? snapshotToken, CancellationToken ct)
    {
        if (pageSize is < 1 or > 100) throw new InvalidTreeCursorException();
        var monthText = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var lastDay = new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
        PageCursor? pageCursor = null;
        SnapshotCursor? snapshotCursor = null;
        int bucket = -1;
        string? clusterStatus = null;
        string? clusterPlacement = null;
        DateOnly lastDate = default;
        DateOnly pinnedAsOf = default;
        if (cursor is not null)
        {
            try
            {
                if (cursor.Length > 2048) throw new FormatException();
                pageCursor = JsonSerializer.Deserialize<PageCursor>(Encoding.UTF8.GetString(Convert.FromBase64String(cursor)));
                if (pageCursor is null || pageCursor.Owner != ownerId || pageCursor.Month != monthText ||
                    pageCursor.PageSize != pageSize || pageCursor.Cluster != cluster ||
                    pageCursor.Generation < 0 || pageCursor.LastId == Guid.Empty ||
                    !DateOnly.TryParseExact(pageCursor.LastDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out lastDate) ||
                    lastDate < month || lastDate > lastDay ||
                    !DateOnly.TryParseExact(pageCursor.AsOf, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out pinnedAsOf) ||
                    pinnedAsOf > lastDay) throw new FormatException();
            }
            catch (Exception e) when (e is FormatException or JsonException or ArgumentException)
            { throw new InvalidTreeCursorException(); }
        }
        if (snapshotToken is not null)
        {
            try
            {
                if (snapshotToken.Length > 2048) throw new FormatException();
                snapshotCursor = JsonSerializer.Deserialize<SnapshotCursor>(Encoding.UTF8.GetString(Convert.FromBase64String(snapshotToken)));
                if (snapshotCursor is null || snapshotCursor.Owner != ownerId || snapshotCursor.Month != monthText ||
                    snapshotCursor.Generation < 0 || !DateOnly.TryParseExact(snapshotCursor.AsOf, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var snapshotAsOf) || snapshotAsOf > lastDay)
                    throw new FormatException();
                if (pageCursor is not null && (pageCursor.Generation != snapshotCursor.Generation || pageCursor.AsOf != snapshotCursor.AsOf))
                    throw new FormatException();
                pinnedAsOf = snapshotAsOf;
            }
            catch (Exception e) when (e is FormatException or JsonException or ArgumentException)
            { throw new InvalidTreeCursorException(); }
        }
        if (cluster is not null)
        {
            var parts = cluster.Split('-');
            if (parts.Length != 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out bucket) ||
                bucket is < 0 or >= 32 || !new[] { "valid", "invalid", "cancelled", "unknown" }.Contains(parts[1]) ||
                !new[] { "branch", "pending", "unknown" }.Contains(parts[2]) ||
                (pageCursor is null && snapshotCursor is null)) throw new InvalidTreeCursorException();
            clusterStatus = parts[1];
            clusterPlacement = parts[2];
        }

        // Every viewed month is pinned. An owner-scoped quota bounds empty identities;
        // sessions and already materialized months are never blocked by that quota.
        var userBefore = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == ownerId, ct);
        if (userBefore is null) return null;
        var exists = await db.MonthlyTrees.AsNoTracking().AnyAsync(t => t.UserId == ownerId && t.Month == month, ct);
        if (!exists)
        {
            await using var initTx = await db.Database.BeginTransactionAsync(ct);
            var owner = await db.Users.FromSql($"SELECT * FROM users WHERE id = {ownerId} FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(ct);
            if (owner is null) return null;
            if (!await db.MonthlyTrees.AsNoTracking().AnyAsync(t => t.UserId == ownerId && t.Month == month, ct))
            {
                var hasSessions = await db.Sessions.AsNoTracking().AnyAsync(s => s.UserId == ownerId &&
                    s.ScoringLocalDate >= month && s.ScoringLocalDate <= lastDay && s.Status != SessionStatus.Active, ct);
                if (!hasSessions)
                {
                    var emptyCount = await db.Database.SqlQueryRaw<int>("""
                        SELECT COUNT(*)::integer AS "Value" FROM monthly_trees AS t
                        WHERE t.user_id = {0} AND NOT EXISTS (
                          SELECT 1 FROM sessions AS s WHERE s.user_id = t.user_id AND s.status <> 0
                            AND s.scoring_local_date >= t.month
                            AND s.scoring_local_date < t.month + INTERVAL '1 month')
                        """, ownerId).SingleAsync(ct);
                    if (emptyCount >= MaxEmptyMonthIdentities) throw new TreeEmptyMonthQuotaException();
                }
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
        var generation = await db.Database.SqlQueryRaw<long>(
            "SELECT COALESCE((SELECT generation FROM monthly_tree_generations WHERE user_id = {0}), 0)::bigint AS \"Value\"", ownerId)
            .SingleAsync(ct);
        if ((pageCursor is not null && pageCursor.Generation != generation) ||
            (snapshotCursor is not null && snapshotCursor.Generation != generation)) throw new TreeSnapshotChangedException();
        var tree = await db.MonthlyTrees.AsNoTracking().SingleOrDefaultAsync(t => t.UserId == ownerId && t.Month == month, ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(),
            TimeZoneInfo.FindSystemTimeZoneById(user.TimeZoneId)).DateTime);
        var asOf = pageCursor is null && snapshotCursor is null ? (today < lastDay ? today : lastDay) : pinnedAsOf;
        if (asOf > today) throw new InvalidTreeCursorException();
        var scoped = db.Sessions.AsNoTracking().Where(s => s.UserId == ownerId &&
            s.ScoringLocalDate >= month && s.ScoringLocalDate <= lastDay && s.Status != SessionStatus.Active);
        var totalSessions = await scoped.CountAsync(ct);
        var validCount = await scoped.CountAsync(s => s.TreeIsValid == true, ct);
        var cancelledCount = await scoped.CountAsync(s => s.Status == SessionStatus.Cancelled, ct);
        var pendingCount = await scoped.CountAsync(s => s.TreeBranchAttached == false, ct);
        var branchCount = await scoped.CountAsync(s => s.TreeBranchAttached == true, ct);
        var unknownMonthCount = await db.Sessions.AsNoTracking()
            .CountAsync(s => s.UserId == ownerId && s.Status != SessionStatus.Active && s.ScoringLocalDate == null, ct);
        var partial = unknownMonthCount > 0 || await scoped.AnyAsync(s =>
            s.TreeIsValid == null || s.TreeTaskType == null || s.TreeBranchAttached == null ||
            s.TreeWorkItemTitle == null, ct);
        var creditText = await db.Database.SqlQueryRaw<string>("""
            SELECT COALESCE(SUM(growth_delta::text::numeric) FILTER (WHERE scoring_status = 1), 0)::text AS "Value"
            FROM sessions WHERE user_id = {0} AND scoring_local_date >= {1} AND scoring_local_date <= {2} AND status <> 0
            """, ownerId, month, lastDay).SingleAsync(ct);
        var creditOverflow = !double.TryParse(creditText, NumberStyles.Float, CultureInfo.InvariantCulture, out var total) || !double.IsFinite(total);
        partial |= creditOverflow;
        var creditedByType = new List<TreeTypeCredit>();
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
            command.CommandText = """
                SELECT tree_task_type::text, SUM(credited_seconds::numeric)::text
                FROM sessions WHERE user_id = @owner AND scoring_local_date >= @first AND scoring_local_date <= @last
                  AND status <> 0 AND tree_task_type IS NOT NULL AND credited_seconds > 0
                GROUP BY tree_task_type ORDER BY tree_task_type
                """;
            foreach (var (name, value) in new (string, object)[] { ("owner", ownerId), ("first", month), ("last", lastDay) })
            {
                var parameter = command.CreateParameter(); parameter.ParameterName = name; parameter.Value = value;
                command.Parameters.Add(parameter);
            }
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var type = int.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
                creditedByType.Add(new TreeTypeCredit(((TaskType)type).ToString(), reader.GetString(1)));
            }
        }
        // Bounded, deterministic visual groups. A bucket may contain several
        // work items and is never presented as an individual semantic branch.
        var clusters = new List<TreeCluster>();
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
            command.CommandText = """
                SELECT get_byte(decode(md5(work_item_id::text), 'hex'), 0) % 32 AS bucket,
                  CASE WHEN status = 2 THEN 'cancelled' WHEN tree_is_valid = true THEN 'valid'
                       WHEN tree_is_valid = false THEN 'invalid' ELSE 'unknown' END AS kind,
                  CASE WHEN tree_branch_attached = true THEN 'branch' WHEN tree_branch_attached = false THEN 'pending'
                       ELSE 'unknown' END AS place, COUNT(*)
                FROM sessions WHERE user_id = @owner AND scoring_local_date >= @first AND scoring_local_date <= @last AND status <> 0
                GROUP BY bucket, kind, place ORDER BY bucket, kind, place
                """;
            foreach (var (name, value) in new (string, object)[] { ("owner", ownerId), ("first", month), ("last", lastDay) })
            {
                var parameter = command.CreateParameter(); parameter.ParameterName = name; parameter.Value = value;
                command.Parameters.Add(parameter);
            }
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var b = reader.GetInt32(0); var kind = reader.GetString(1); var place = reader.GetString(2);
                clusters.Add(new TreeCluster($"{b.ToString(CultureInfo.InvariantCulture)}-{kind}-{place}", kind, place, reader.GetInt64(3)));
            }
        }

        var streakIncomplete = await db.Sessions.AsNoTracking().AnyAsync(s =>
            s.UserId == ownerId && s.Status == SessionStatus.Completed &&
            ((s.ScoringLocalDate == null && s.TreeIsValid != false) ||
             (s.ScoringLocalDate <= lastDay && s.TreeIsValid == null)), ct);
        int? streak = null;
        if (!streakIncomplete)
        {
            var last = await scoped.Where(s => s.TreeIsValid == true).MaxAsync(s => s.ScoringLocalDate, ct);
            streak = 0;
            if (last is { } day)
            {
                var first = DateOnly.FromDayNumber(Math.Max(DateOnly.MinValue.DayNumber, day.DayNumber - 365));
                var days = (await db.Sessions.AsNoTracking().Where(s => s.UserId == ownerId &&
                    s.TreeIsValid == true && s.ScoringLocalDate >= first && s.ScoringLocalDate <= day)
                    .Select(s => s.ScoringLocalDate!.Value).Distinct().ToListAsync(ct)).ToHashSet();
                var current = day;
                while (days.Contains(current))
                {
                    streak++;
                    if (current == first || current == DateOnly.MinValue) break;
                    current = current.AddDays(-1);
                }
                if (streak == 366 && first != DateOnly.MinValue) { streak = null; streakIncomplete = true; }
            }
        }

        IQueryable<Domain.Entities.SessionModule.Session> pageSource;
        if (cluster is not null && pageCursor is not null)
            pageSource = db.Sessions.FromSql($"SELECT * FROM sessions WHERE user_id = {ownerId} AND get_byte(decode(md5(work_item_id::text), 'hex'), 0) % 32 = {bucket} AND (scoring_local_date, id) > ({lastDate}, {pageCursor.LastId})");
        else if (cluster is not null)
            pageSource = db.Sessions.FromSql($"SELECT * FROM sessions WHERE user_id = {ownerId} AND get_byte(decode(md5(work_item_id::text), 'hex'), 0) % 32 = {bucket}");
        else if (pageCursor is not null)
            pageSource = db.Sessions.FromSql($"SELECT * FROM sessions WHERE user_id = {ownerId} AND (scoring_local_date, id) > ({lastDate}, {pageCursor.LastId})");
        else pageSource = db.Sessions;
        if (clusterStatus == "cancelled") pageSource = pageSource.Where(s => s.Status == SessionStatus.Cancelled);
        else if (clusterStatus == "valid") pageSource = pageSource.Where(s => s.Status != SessionStatus.Cancelled && s.TreeIsValid == true);
        else if (clusterStatus == "invalid") pageSource = pageSource.Where(s => s.Status != SessionStatus.Cancelled && s.TreeIsValid == false);
        else if (clusterStatus == "unknown") pageSource = pageSource.Where(s => s.Status != SessionStatus.Cancelled && s.TreeIsValid == null);
        if (clusterPlacement == "branch") pageSource = pageSource.Where(s => s.TreeBranchAttached == true);
        else if (clusterPlacement == "pending") pageSource = pageSource.Where(s => s.TreeBranchAttached == false);
        else if (clusterPlacement == "unknown") pageSource = pageSource.Where(s => s.TreeBranchAttached == null);
        var rows = await pageSource.AsNoTracking().Where(s => s.UserId == ownerId &&
                s.ScoringLocalDate >= month && s.ScoringLocalDate <= lastDay && s.Status != SessionStatus.Active)
            .OrderBy(s => s.ScoringLocalDate).ThenBy(s => s.Id).Take(pageSize + 1)
            .Select(s => new { s.Id, s.WorkItemId, s.StartedAtServer,
                Tree = new SessionTreeEvidence(s.ScoringLocalDate, s.TreeIsValid, s.TreeBranchAttached,
                    s.TreeTaskType, s.TreeWorkItemTitle, s.TreeProjectName, s.DailyCapApplied),
                CanonicalTitle = db.Sessions.Where(first => first.UserId == ownerId && first.WorkItemId == s.WorkItemId &&
                    first.Status != SessionStatus.Active && first.ScoringLocalDate >= month && first.ScoringLocalDate <= lastDay)
                    .OrderBy(first => first.ScoringLocalDate).ThenBy(first => first.Id)
                    .Select(first => first.TreeWorkItemTitle).FirstOrDefault(),
                s.Status, s.ScoringStatus, s.QualityScore, s.GrossSeconds, s.EffectiveSeconds, s.CreditedSeconds,
                s.GrowthDelta, s.ScoringFlags }).ToListAsync(ct);
        string? nextCursor = null;
        if (rows.Count > pageSize)
        {
            rows.RemoveAt(rows.Count - 1);
            var last = rows[^1];
            var next = new PageCursor(ownerId, monthText, asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                generation, last.Tree.LocalDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), last.Id, pageSize, cluster);
            nextCursor = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(next)));
        }
        var items = rows.GroupBy(s => s.WorkItemId).OrderBy(g => g.Key)
            .Select(g => new TreeWorkItem(g.Key, g.First().CanonicalTitle, g.Select(s => new TreeSession(
                s.Id, s.Tree.LocalDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                s.Tree.Status(s.Status), s.Tree.Placement,
                s.ScoringStatus == ScoringStatus.Scored ? s.QualityScore : null,
                s.GrossSeconds, s.EffectiveSeconds, s.CreditedSeconds,
                s.ScoringStatus == ScoringStatus.Scored ? s.GrowthDelta : null,
                s.Tree.Type?.ToString(), ScoreFlagNames.From(s.ScoringFlags), s.Tree.WorkItemTitle)
            {
                ServerStartTime = s.StartedAtServer,
                ProjectNameAtScoring = s.Tree.ProjectName,
                DailyCapApplied = s.Tree.DailyCapApplied(s.ScoringStatus, s.CreditedSeconds)
            }).ToArray())).ToArray();
        await tx.CommitAsync(ct);
        var snapshot = new SnapshotCursor(ownerId, monthText, asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), generation);
        var nextSnapshotToken = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snapshot)));
        return new TreeMonthSnapshot(monthText, asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            (tree?.Seed ?? user.Seed).ToString(CultureInfo.InvariantCulture), tree?.RulesVersion ?? 1,
            generation.ToString(CultureInfo.InvariantCulture), partial, unknownMonthCount,
            creditOverflow ? null : total, creditOverflow, streak, streakIncomplete, items,
            tree is not null, nextCursor, totalSessions, validCount, cancelledCount, pendingCount, branchCount, creditedByType,
            nextSnapshotToken, clusters);
    }
}
