using Application.SessionModule.Abstractions;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using Application.ScoringModule.Abstractions;
using Application.ScoringModule.Contracts;
using Application.ScoringModule.Services;
using Infrastructure.ScoringModule;
using Microsoft.Extensions.Logging;
using Domain.Entities.SessionModule;
using Domain.Entities.MonthlyTreeModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text;
namespace Infrastructure.SessionModule.Persistence;

public sealed class SessionStore(FocusDbContext db, IScoringConfigProvider? configProvider = null,
    IScoringService? scorer = null, ILogger<SessionStore>? logger = null,
    SessionTimeoutCursor? cursor = null) : ISessionStore
{
    private readonly SessionTimeoutCursor timeoutCursor = cursor ?? new();
    public async Task<int?> GetDefaultSessionMinutesAsync(Guid ownerId, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(x => x.Id == ownerId)
            .Select(x => (int?)x.DefaultSessionMinutes).SingleOrDefaultAsync(ct);

    // Q1/Q3: chi doc, scope owner + Active, AsNoTracking + projection, truyen ct.
    // Khong navigation User/Events, khong transaction ghi/FOR UPDATE.
    public async Task<ActiveSessionSnapshot?> GetActiveSessionAsync(Guid ownerId, CancellationToken ct) =>
        await db.Sessions.AsNoTracking()
            .Where(x => x.UserId == ownerId && x.Status == SessionStatus.Active)
            .Select(x => new ActiveSessionSnapshot(x.Id, x.WorkItemId, x.StartedAtServer,
                x.PlannedSeconds, x.Status))
            .SingleOrDefaultAsync(ct);

    // Q2/Q3/Q4: doc mot phien thuoc owner, AsNoTracking + projection mot snapshot.
    // Owner scope ngay trong query nen missing/foreign/Guid.Empty deu null -> 404.
    // Khong FOR UPDATE, khong navigation User/Events, khong ghi, khong chay timeout.
    public async Task<SessionReadSnapshot?> GetSessionAsync(Guid ownerId, Guid sessionId,
        CancellationToken ct) =>
        await db.Sessions.AsNoTracking()
            .Where(x => x.Id == sessionId && x.UserId == ownerId && x.WorkItem.UserId == ownerId)
            .Select(x => new SessionReadSnapshot(x.Id, x.WorkItemId, x.Status, x.StartedAtServer,
                x.EndedAtServer, x.PlannedSeconds, x.GrossSeconds,
                new SessionNotes(x.QuickNote, x.Done, x.NextAction, x.NotesVersion, x.WorkItem.ContextVersion),
                x.EffectiveSeconds,
                x.QualityScore, x.GrowthDelta, x.CreditedSeconds, x.ScoringStatus, x.ScoringFlags,
                new SessionTreeEvidence(x.ScoringLocalDate, x.TreeIsValid, x.TreeBranchAttached,
                    x.TreeTaskType, x.TreeWorkItemTitle, x.TreeProjectName, x.DailyCapApplied)))
            .SingleOrDefaultAsync(ct);

    public async Task<(SaveSessionNotesOutcome Outcome, SessionNotes? Notes)> TrySaveNotesAsync(
        Guid ownerId, Guid sessionId, SaveSessionNotes command, CancellationToken ct)
    {
        // Cùng thứ tự khóa với End và sửa công việc. Phiên mới không thể kết thúc giữa lúc kiểm tra và ghi.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var owner = await db.Users.FromSql($"SELECT * FROM users WHERE id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (owner is null) return (SaveSessionNotesOutcome.NotFound, null);
        var session = await db.Sessions
            .FromSql($"SELECT * FROM sessions WHERE id = {sessionId} AND user_id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (session is null) return (SaveSessionNotesOutcome.NotFound, null);
        var item = await db.WorkItems.SingleOrDefaultAsync(
            x => x.Id == session.WorkItemId && x.UserId == ownerId, ct);
        if (item is null) return (SaveSessionNotesOutcome.NotFound, null);

        var isLatest = !command.NextAction.HasValue || sessionId == await db.Sessions.AsNoTracking()
            .Where(x => x.UserId == ownerId && x.WorkItemId == item.Id && x.Status == SessionStatus.Completed)
            .OrderByDescending(x => x.EndedAtServer).ThenByDescending(x => x.Id)
            .Select(x => x.Id).FirstOrDefaultAsync(ct);
        var current = new SessionNotes(session.QuickNote, session.Done, session.NextAction,
            session.NotesVersion, item.ContextVersion);
        var notes = SessionNotesPolicy.Resolve(command, current, session.Status, isLatest, item.NextAction,
            session.HandoffSourceVersion, session.HandoffSourceContextVersion);
        if (notes is null) return (SaveSessionNotesOutcome.Conflict, null);
        if (notes == current) return (SaveSessionNotesOutcome.Saved, current);

        session.QuickNote = notes.QuickNote;
        session.Done = notes.Done;
        session.NextAction = notes.NextAction;
        session.NotesVersion = notes.Version;
        if (command.NextAction.HasValue)
        {
            session.HandoffSourceVersion = command.Version;
            session.HandoffSourceContextVersion = command.ContextVersion;
        }
        if (notes.ContextVersion != item.ContextVersion)
        {
            item.NextAction = notes.NextAction;
            item.ContextVersion = notes.ContextVersion;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (SaveSessionNotesOutcome.Saved, notes);
    }

    public async Task<(StartSessionOutcome Outcome, Session? Session, Guid ActiveSessionId)> TryStartAsync(
        Guid ownerId, Guid workItemId, int plannedSeconds, TimeProvider clock, CancellationToken ct)
    {
        // Thứ tự khóa User trước, cùng chiều với graph M2 để start/delete/status
        // đồng thời không deadlock và kết quả tuần tự hợp lệ.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var owner = await db.Users
            .FromSql($"SELECT * FROM users WHERE id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (owner is null) return (StartSessionOutcome.WorkItemNotFound, null, Guid.Empty);

        var workItem = await db.WorkItems.AsNoTracking()
            .Where(x => x.Id == workItemId && x.UserId == ownerId)
            .Select(x => new { x.Id, x.Status }).SingleOrDefaultAsync(ct);
        if (workItem is null) return (StartSessionOutcome.WorkItemNotFound, null, Guid.Empty);
        if (workItem.Status != WorkItemStatus.Open)
            return (StartSessionOutcome.WorkItemNotOpen, null, Guid.Empty);

        var activeId = await db.Sessions.AsNoTracking()
            .Where(x => x.UserId == ownerId && x.Status == SessionStatus.Active)
            .Select(x => x.Id).SingleOrDefaultAsync(ct);
        if (activeId != Guid.Empty) return (StartSessionOutcome.ActiveSessionExists, null, activeId);

        var session = new Session {
            UserId = ownerId, WorkItemId = workItemId, StartedAtServer = clock.GetUtcNow(),
            EndedAtServer = null, PlannedSeconds = plannedSeconds, GrossSeconds = 0,
            Status = SessionStatus.Active
        };
        db.Sessions.Add(session);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
            { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Race hai start đồng thời: unique Active thắng một, còn lại đọc lại phiên đã thắng.
            await tx.RollbackAsync(ct);
            var winner = await db.Sessions.AsNoTracking()
                .Where(x => x.UserId == ownerId && x.Status == SessionStatus.Active)
                .Select(x => x.Id).SingleOrDefaultAsync(ct);
            return (StartSessionOutcome.ActiveSessionExists, null, winner);
        }
        await tx.CommitAsync(ct);
        return (StartSessionOutcome.Started, session, Guid.Empty);
    }

    public async Task<(RecordEventsOutcome Outcome, int InsertedCount)> TryRecordEventsAsync(Guid ownerId,
        Guid sessionId, IReadOnlyList<(SessionEventData Event, DateTimeOffset ServerTs, bool IsSuspicious)> batch,
        CancellationToken ct)
    {
        // Khóa row session để phối hợp với end/worker (task 03/04 dùng cùng khóa).
        // Không cần thêm lock User: session đã scope owner ngay trong câu khóa.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var session = await db.Sessions
            .FromSql($"SELECT * FROM sessions WHERE id = {sessionId} AND user_id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (session is null) return (RecordEventsOutcome.SessionNotFound, 0);
        if (session.Status != SessionStatus.Active) return (RecordEventsOutcome.SessionClosed, 0);

        // SaveChanges không có ON CONFLICT nên dùng multi-row INSERT với DO NOTHING:
        // trùng (kể cả concurrent) giữ payload/server time lần đầu, không 500.
        // Interceptor không chạy qua raw SQL nên tự điền CreatedAt/UpdatedAt.
        var sql = new StringBuilder("INSERT INTO activity_events " +
            "(id, session_id, type, source, server_ts, client_ts, client_event_id, is_suspicious, created_at, updated_at) VALUES ");
        var parameters = new List<NpgsqlParameter>();
        for (var i = 0; i < batch.Count; i++)
        {
            if (i > 0) sql.Append(',');
            sql.Append($"(@p{i}_id,@p{i}_sid,@p{i}_type,@p{i}_source,@p{i}_sts,@p{i}_cts,@p{i}_cid,@p{i}_sus,@p{i}_ca,@p{i}_ua)");
            var (e, serverTs, suspicious) = batch[i];
            var now = serverTs;
            parameters.AddRange([
                new NpgsqlParameter($"p{i}_id", Guid.CreateVersion7()),
                new NpgsqlParameter($"p{i}_sid", sessionId),
                new NpgsqlParameter($"p{i}_type", (int)e.Type),
                new NpgsqlParameter($"p{i}_source", (int)e.Source),
                new NpgsqlParameter($"p{i}_sts", serverTs),
                new NpgsqlParameter($"p{i}_cts", e.ClientTs),
                new NpgsqlParameter($"p{i}_cid", e.ClientEventId),
                new NpgsqlParameter($"p{i}_sus", suspicious),
                new NpgsqlParameter($"p{i}_ca", now),
                new NpgsqlParameter($"p{i}_ua", now)
            ]);
        }
        sql.Append(" ON CONFLICT (session_id, client_event_id) DO NOTHING");
        var inserted = await db.Database.ExecuteSqlRawAsync(sql.ToString(), parameters.ToArray(), ct);
        await tx.CommitAsync(ct);
        return (RecordEventsOutcome.Recorded, inserted);
    }

    public async Task<(EndSessionOutcome Outcome, Session? Session)> TryEndSessionAsync(Guid ownerId,
        Guid sessionId, SessionStatus status, TimeProvider clock, CancellationToken ct)
    {
        // Cùng khóa row session với events/task 04: end/events đồng thời có thứ tự
        // tuần tự, chốt một lần, retry trả bản đã lưu.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var owner = await db.Users.FromSql($"SELECT * FROM users WHERE id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (owner is null) return (EndSessionOutcome.SessionNotFound, null);
        var session = await db.Sessions
            .FromSql($"SELECT * FROM sessions WHERE id = {sessionId} AND user_id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (session is null) return (EndSessionOutcome.SessionNotFound, null);
        if (session.Status != SessionStatus.Active) return (EndSessionOutcome.AlreadyClosed, session);
        await db.Database.ExecuteSqlRawAsync("SELECT set_config('focus.monthly_tree_writer', '1', true)", ct);
        await ScoreAndCloseAsync(session, owner.TimeZoneId, status, clock.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // F01: trả giá trị thực đã lưu (reload), không trả entity đang tracking —
        // retry đọc lại từ DB nên hai response phải khớp chính xác, kể cả tick dưới microsecond.
        var persisted = await db.Sessions.AsNoTracking().SingleAsync(x => x.Id == session.Id, ct);
        return (EndSessionOutcome.Ended, persisted);
    }

    public async Task<int> CloseExpiredActiveSessionsAsync(DateTimeOffset now, int batchSize,
        CancellationToken ct)
    {
        // A host-wide cursor bounds attempts per scan and rotates past failures.
        if (batchSize <= 0) return 0;
        await timeoutCursor.Gate.WaitAsync(ct);
        try
        {
        var closed = 0;
        var lastStart = timeoutCursor.LastStart;
        var lastId = timeoutCursor.LastId;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var page = lastStart is null
                ? await db.Sessions.FromSql($"""
                    SELECT * FROM sessions WHERE status = {(int)SessionStatus.Active}
                      AND started_at_server + make_interval(secs => planned_seconds + {SessionTimeoutPolicy.GraceSeconds}) < {now}
                    ORDER BY started_at_server, id LIMIT {batchSize}
                    """).AsNoTracking().ToListAsync(ct)
                : await db.Sessions.FromSql($"""
                    SELECT * FROM sessions WHERE status = {(int)SessionStatus.Active}
                      AND started_at_server + make_interval(secs => planned_seconds + {SessionTimeoutPolicy.GraceSeconds}) < {now}
                      AND (started_at_server, id) > ({lastStart.Value}, {lastId})
                    ORDER BY started_at_server, id LIMIT {batchSize}
                    """).AsNoTracking().ToListAsync(ct);
            if (page.Count == 0)
            {
                timeoutCursor.LastStart = null;
                timeoutCursor.LastId = Guid.Empty;
                if (lastStart is null) break;
                lastStart = null;
                lastId = Guid.Empty;
                continue;
            }
            foreach (var candidate in page)
            {
                ct.ThrowIfCancellationRequested();
                timeoutCursor.LastStart = candidate.StartedAtServer;
                timeoutCursor.LastId = candidate.Id;
                try
                {
                    await using var tx = await db.Database.BeginTransactionAsync(ct);
                    var owner = await db.Users.FromSql($"SELECT * FROM users WHERE id = {candidate.UserId} FOR UPDATE SKIP LOCKED")
                        .SingleOrDefaultAsync(ct);
                    if (owner is null) continue;
                    var session = await db.Sessions.FromSql($"SELECT * FROM sessions WHERE id = {candidate.Id} FOR UPDATE SKIP LOCKED")
                        .SingleOrDefaultAsync(ct);
                    if (session is null || session.Status != SessionStatus.Active ||
                        SessionTimeoutPolicy.PolicyEnd(session.StartedAtServer, session.PlannedSeconds) >= now)
                        continue;
                    await db.Database.ExecuteSqlRawAsync("SELECT set_config('focus.monthly_tree_writer', '1', true)", ct);
                    await ScoreAndCloseAsync(session, owner.TimeZoneId, SessionStatus.Cancelled,
                        SessionTimeoutPolicy.PolicyEnd(session.StartedAtServer, session.PlannedSeconds), ct);
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    closed++;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    // Do not log event payload, account identifiers or exception details.
                    logger?.LogWarning("Could not score a timed-out session ({ErrorType}); retrying on a later scan.", ex.GetType().Name);
                }
                finally { db.ChangeTracker.Clear(); }
            }
            break;
        }
        return closed;
        }
        finally { timeoutCursor.Gate.Release(); }
    }

    private async Task ScoreAndCloseAsync(Session session, string timeZoneId, SessionStatus status,
        DateTimeOffset end, CancellationToken ct)
    {
        var workItem = await db.WorkItems
            .FromSql($"SELECT * FROM work_items WHERE id = {session.WorkItemId} AND user_id = {session.UserId} FOR UPDATE")
            .SingleAsync(ct);
        ScoringConfig config;
        if (configProvider is not null)
            config = await configProvider.GetAsync(token => ScoringConfigProvider.LoadFromDbAsync(db, token), ct);
        else config = await ScoringConfigProvider.LoadFromDbAsync(db, ct);
        Close(session, status, end);
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(session.EndedAtServer!.Value, timeZone).DateTime);
        var events = await db.ActivityEvents.AsNoTracking().Where(e => e.SessionId == session.Id)
            .Select(e => new ScoringEvent(e.ClientTs, e.ServerTs, e.ClientEventId, e.Type, e.IsSuspicious))
            .ToListAsync(ct);
        var result = (scorer ?? new ScoringService()).Score(new ScoringInput(session.StartedAtServer,
            session.EndedAtServer.Value, session.GrossSeconds, status, workItem.Type, events), config);
        var used = await db.Sessions.AsNoTracking()
            .Where(s => s.UserId == session.UserId && s.ScoringStatus == ScoringStatus.Scored && s.ScoringLocalDate == localDate)
            .SumAsync(s => (long?)s.CreditedSeconds, ct) ?? 0;
        var credited = result.IsValidSession ? (int)Math.Min(result.EffectiveSeconds,
            Math.Max(0L, (long)config.DailyValidCapSeconds - used)) : 0;
        session.EffectiveSeconds = result.EffectiveSeconds;
        session.QualityScore = result.QualityScore;
        session.CreditedSeconds = credited;
        session.DailyCapApplied = result.IsValidSession && credited < result.EffectiveSeconds;
        session.ScoringLocalDate = localDate;
        session.ScoringFlags = result.Flags;
        session.ScoringStatus = ScoringStatus.Scored;
        session.TreeIsValid = result.IsValidSession;
        session.TreeTaskType = workItem.Type;
        session.TreeBranchAttached = workItem.Status == WorkItemStatus.Done;
        session.TreeWorkItemTitle = workItem.Title;
        session.TreeProjectName = workItem.ProjectName;
        var owner = db.Users.Local.Single(x => x.Id == session.UserId);
        var month = new DateOnly(localDate.Year, localDate.Month, 1);
        var tree = await db.MonthlyTrees.SingleOrDefaultAsync(t => t.UserId == owner.Id && t.Month == month, ct);
        if (tree is null)
        {
            tree = new MonthlyTree { UserId = owner.Id, Month = month, Seed = owner.Seed };
            db.MonthlyTrees.Add(tree);
        }
        tree.Revision = checked(tree.Revision + 1);
        session.GrowthDelta = credited * config.TypeWeights[workItem.Type] * result.QualityScore;
        workItem.ActualSeconds = checked(workItem.ActualSeconds + credited);
    }

    // Cùng primitive đóng phiên cho end thủ công và timeout: clock lùi dùng StartedAtServer,
    // GrossSeconds = floor elapsed, clamp trước cast Int32 (D4).
    private static void Close(Session session, SessionStatus status, DateTimeOffset endedInstant)
    {
        var (endedAt, gross) = SessionTiming.Finish(session.StartedAtServer, endedInstant);
        session.EndedAtServer = endedAt;
        session.GrossSeconds = gross;
        session.Status = status;
    }

    // Đếm theo chủ, việc và trạng thái trước khi lọc ngày. Đọc cả hai kết quả trên cùng snapshot.
    public async Task<SessionHistorySlice> ListSessionsAsync(Guid ownerId, SessionHistoryFilter filter,
        SessionHistoryPosition? after, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var sessions = db.Sessions.AsNoTracking().Where(s => s.UserId == ownerId && s.WorkItem.UserId == ownerId &&
            s.Status != SessionStatus.Active && s.EndedAtServer != null);
        if (filter.WorkItemId is { } workItemId) sessions = sessions.Where(s => s.WorkItemId == workItemId);
        if (filter.Status is { } status) sessions = sessions.Where(s => s.Status == status);
        var unknown = await sessions.CountAsync(s => s.ScoringLocalDate == null, ct);
        if (filter.From is { } from) sessions = sessions.Where(s => s.ScoringLocalDate >= from);
        if (filter.To is { } to) sessions = sessions.Where(s => s.ScoringLocalDate <= to);
        if (after is not null)
            sessions = sessions.Where(s => EF.Functions.LessThan(
                ValueTuple.Create(s.EndedAtServer!.Value, s.Id), ValueTuple.Create(after.EndedAt, after.SessionId)));

        var rows = await sessions.OrderByDescending(s => s.EndedAtServer).ThenByDescending(s => s.Id)
            .Take(filter.PageSize + 1)
            .Select(s => new SessionHistoryItem(s.Id, s.WorkItemId, s.Status.ToString(), s.StartedAtServer,
                s.EndedAtServer!.Value, s.PlannedSeconds, s.GrossSeconds, s.EffectiveSeconds, s.CreditedSeconds,
                s.ScoringLocalDate, s.TreeTaskType.HasValue ? s.TreeTaskType.Value.ToString() : null,
                s.TreeWorkItemTitle, s.TreeProjectName,
                new SessionNotes(s.QuickNote, s.Done, s.NextAction, s.NotesVersion, s.WorkItem.ContextVersion)))
            .ToListAsync(ct);
        await tx.CommitAsync(ct);
        SessionHistoryPosition? next = null;
        if (rows.Count > filter.PageSize)
        {
            rows.RemoveAt(filter.PageSize);
            next = new SessionHistoryPosition(rows[^1].ServerEndTime, rows[^1].SessionId);
        }
        return new SessionHistorySlice(rows, next, unknown);
    }

    public async Task<WeeklyStatsSnapshot> GetWeeklyStatsAsync(Guid ownerId, DateOnly first, DateOnly last, CancellationToken ct)
    {
        // Cùng một snapshot cho cả ba phân bổ, kể cả khi một phiên kết thúc giữa các truy vấn.
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var candidates = db.Sessions.AsNoTracking()
            .Where(s => s.UserId == ownerId && s.WorkItem.UserId == ownerId &&
                s.Status == SessionStatus.Completed && s.TreeIsValid != false)
            .Select(s => new
            {
                Date = s.ScoringLocalDate, Type = s.TreeTaskType, Project = s.TreeProjectName,
                Credit = s.ScoringStatus == ScoringStatus.Scored ? s.CreditedSeconds : null
            });
        var unknownDateCount = await candidates.CountAsync(s => s.Date == null, ct);
        var week = candidates.Where(s => s.Date >= first && s.Date <= last);
        var days = await week.GroupBy(s => s.Date!.Value)
            .Select(g => new WeeklyDay(g.Key,
                g.Any(s => s.Credit != null) ? g.Sum(s => (long?)s.Credit) : null,
                g.Any(s => s.Credit == null)))
            .ToListAsync(ct);
        var known = week.Where(s => s.Credit != null);
        var types = await known.GroupBy(s => s.Type)
            .Select(g => new { Type = g.Key, Seconds = g.Sum(s => (long)s.Credit!.Value) })
            .OrderByDescending(g => g.Seconds).ThenBy(g => g.Type)
            .ToListAsync(ct);
        var projects = await known.GroupBy(s => s.Project == null || s.Project.Trim() == "" ? null : s.Project)
            .Select(g => new { Name = g.Key, Seconds = g.Sum(s => (long)s.Credit!.Value) })
            .OrderByDescending(g => g.Seconds).ThenBy(g => g.Name)
            .ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new WeeklyStatsSnapshot(days,
            types.Select(t => new WeeklyTaskType(t.Type?.ToString(), t.Seconds)).ToArray(),
            projects.Select(p => new WeeklyProject(p.Name, p.Seconds)).ToArray(), unknownDateCount);
    }
}
