using Application.SessionModule.Abstractions;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using Domain.Entities.SessionModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text;
namespace Infrastructure.SessionModule.Persistence;

public sealed class SessionStore(FocusDbContext db) : ISessionStore
{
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
            .Where(x => x.Id == sessionId && x.UserId == ownerId)
            .Select(x => new SessionReadSnapshot(x.Id, x.WorkItemId, x.Status, x.StartedAtServer,
                x.EndedAtServer, x.PlannedSeconds, x.GrossSeconds))
            .SingleOrDefaultAsync(ct);

    public async Task<(StartSessionOutcome Outcome, Session? Session, Guid ActiveSessionId)> TryStartAsync(
        Guid ownerId, Guid workItemId, int plannedSeconds, DateTimeOffset startedAt, CancellationToken ct)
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
            UserId = ownerId, WorkItemId = workItemId, StartedAtServer = startedAt,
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
        var session = await db.Sessions
            .FromSql($"SELECT * FROM sessions WHERE id = {sessionId} AND user_id = {ownerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (session is null) return (EndSessionOutcome.SessionNotFound, null);
        if (session.Status != SessionStatus.Active) return (EndSessionOutcome.AlreadyClosed, session);
        Close(session, status, clock.GetUtcNow());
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
        // D5: quét trang Active quá mốc now > StartedAtServer + PlannedSeconds + 7200 giây,
        // tối đa batchSize, khóa SKIP LOCKED để worker/process khác không giẫm lên nhau.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var expired = await db.Sessions
            .FromSql($"""
                SELECT * FROM sessions
                WHERE status = {(int)SessionStatus.Active}
                  AND started_at_server + make_interval(secs => planned_seconds + {SessionTimeoutPolicy.GraceSeconds}) < {now}
                ORDER BY started_at_server
                LIMIT {batchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);
        foreach (var session in expired)
            // D4: chốt theo mốc chính sách, không theo lúc worker tỉnh lại; cùng primitive
            // SessionTiming.Finish với end thủ công (floor elapsed, clamp Int32).
            Close(session, SessionStatus.Cancelled,
                SessionTimeoutPolicy.PolicyEnd(session.StartedAtServer, session.PlannedSeconds));
        if (expired.Count > 0) await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return expired.Count;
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
}
