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

    // Q2/Q3/Q4: chỉ đọc persisted, không auto-end/ghi. Active giữ serverEndTime/grossSeconds
    // null để phân biệt "chưa chốt" với phiên đóng bằng 0 giây; phiên đóng trả giá trị persisted.
    public async Task<SessionRead?> GetSessionAsync(Guid ownerId, Guid sessionId, CancellationToken ct)
    {
        var snapshot = await store.GetSessionAsync(ownerId, sessionId, ct);
        if (snapshot is null) return null;
        var active = snapshot.Status == Domain.Enums.SessionStatus.Active;
        var tree = active ? default : snapshot.Tree;
        return new SessionRead(snapshot.SessionId, snapshot.WorkItemId, snapshot.Status.ToString(),
            snapshot.ServerStartTime, active ? null : snapshot.ServerEndTime,
            snapshot.PlannedSeconds, active ? null : snapshot.GrossSeconds,
            active ? null : snapshot.EffectiveSeconds, active ? null : snapshot.QualityScore,
            active ? null : snapshot.GrowthDelta, snapshot.CreditedSeconds,
            snapshot.ScoringStatus.ToString(), ScoreFlagNames.From(snapshot.ScoringFlags),
            tree.LocalDate, tree.Status(snapshot.Status), tree.Placement, tree.Type?.ToString(),
            tree.WorkItemTitle, tree.ProjectName, tree.DailyCapApplied(snapshot.ScoringStatus, snapshot.CreditedSeconds),
            snapshot.Notes);
    }

    public Task<(SaveSessionNotesOutcome Outcome, SessionNotes? Notes)> SaveNotesAsync(
        Guid ownerId, Guid sessionId, SaveSessionNotes command, CancellationToken ct) =>
        store.TrySaveNotesAsync(ownerId, sessionId, command, ct);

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

    public Task<SessionHistorySlice> ListSessionsAsync(Guid ownerId, SessionHistoryFilter filter,
        SessionHistoryPosition? after, CancellationToken ct) =>
        store.ListSessionsAsync(ownerId, filter, after, ct);

    public async Task<WeeklyStats> GetWeeklyStatsAsync(Guid ownerId, DateOnly weekStart, CancellationToken ct)
    {
        var snapshot = await store.GetWeeklyStatsAsync(ownerId, weekStart, weekStart.AddDays(6), ct);
        var recorded = snapshot.Days.ToDictionary(day => day.Date);
        long? total = recorded.Count > 0 && recorded.Values.All(day => day.CreditedSeconds is null)
            ? null : recorded.Values.Sum(day => day.CreditedSeconds);
        var days = Enumerable.Range(0, 7).Select(weekStart.AddDays)
            .Select(date => recorded.GetValueOrDefault(date) ?? new WeeklyDay(date, 0, false)).ToArray();
        var partial = snapshot.UnknownDateCount > 0 || days.Any(day => day.Partial)
            || snapshot.ByTaskType.Any(group => group.TaskType is null)
            || snapshot.ByProject.Any(group => group.ProjectName is null);
        return new WeeklyStats(weekStart, total, days, snapshot.ByTaskType, snapshot.ByProject, partial, snapshot.UnknownDateCount);
    }
}
