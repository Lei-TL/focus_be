using Application.SessionModule.Abstractions;
using Application.SessionModule.Contracts;
namespace Application.SessionModule.Services;

public sealed class SessionApplicationService(ISessionStore store, TimeProvider clock)
{
    public async Task<(StartSessionOutcome Outcome, SessionDetail? Detail, Guid ActiveSessionId)> StartAsync(
        Guid ownerId, Guid workItemId, int? plannedSeconds, CancellationToken ct)
    {
        // D1: thiếu/null dùng DefaultSessionMinutes của user đổi sang giây tại boundary.
        var planned = plannedSeconds ?? (await store.GetDefaultSessionMinutesAsync(ownerId, ct) ?? 50) * 60;
        var now = clock.GetUtcNow();
        var (outcome, session, activeId) = await store.TryStartAsync(ownerId, workItemId, planned, now, ct);
        return (outcome, session is null ? null : SessionDetail.From(session), activeId);
    }

    // Q1/Q3: chỉ đọc trạng thái persisted, không auto-end/ghi. serverNow lấy từ clock
    // SAU truy vấn để phục vụ timer gần đúng.
    public async Task<CurrentSession?> GetCurrentAsync(Guid ownerId, CancellationToken ct)
    {
        var snapshot = await store.GetActiveSessionAsync(ownerId, ct);
        return snapshot is null ? null : new CurrentSession(snapshot.SessionId, snapshot.WorkItemId,
            snapshot.Status.ToString(), snapshot.ServerStartTime, snapshot.PlannedSeconds, clock.GetUtcNow());
    }

    public async Task<(RecordEventsOutcome Outcome, RecordedEvents? Counts)> RecordEventsAsync(
        Guid ownerId, Guid sessionId, IReadOnlyList<SessionEventData> events, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // Dedupe trong lô giữ lần đầu; ServerTs chung một mốc nhận lô.
        var seen = new HashSet<Guid>();
        var batch = events.Where(e => seen.Add(e.ClientEventId))
            .Select(e => (Event: e, ServerTs: now,
                IsSuspicious: Math.Abs((e.ClientTs - now).TotalSeconds) > 300)).ToList();
        var (outcome, inserted) = await store.TryRecordEventsAsync(ownerId, sessionId, batch, ct);
        return outcome == RecordEventsOutcome.Recorded
            ? (outcome, new RecordedEvents(events.Count, inserted, events.Count - inserted))
            : (outcome, null);
    }

    public async Task<(EndSessionOutcome Outcome, EndedSessionDetail? Detail)> EndSessionAsync(
        Guid ownerId, Guid sessionId, Domain.Enums.SessionStatus status, CancellationToken ct)
    {
        var (outcome, session) = await store.TryEndSessionAsync(
            ownerId, sessionId, status, clock, ct);
        return (outcome, session is null ? null : EndedSessionDetail.From(session));
    }
}
