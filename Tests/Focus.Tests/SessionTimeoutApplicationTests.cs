using Application.SessionModule.Abstractions;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using Domain.Entities.SessionModule;
using Domain.Enums;
using Xunit;
namespace Focus.Tests;

public sealed class SessionTimeoutApplicationTests
{
    [Fact]
    public async Task Scan_uses_clock_now_and_policy_batch_size()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var store = new FakeStore { ClosedCount = 3 };
        var scanner = new SessionTimeoutService(store, new FixedClock(now));

        var closed = await scanner.ScanOnceAsync(default);

        Assert.Equal(3, closed);
        Assert.Equal(now, store.ReceivedNow);
        Assert.Equal(SessionTimeoutPolicy.BatchSize, store.ReceivedBatchSize);
    }

    [Fact]
    public void Policy_end_is_start_plus_planned_plus_grace()
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(start.AddSeconds(900 + 7200), SessionTimeoutPolicy.PolicyEnd(start, 900));
    }

    [Fact]
    public void Policy_end_clamps_when_instant_overflows()
    {
        var start = DateTimeOffset.MaxValue.AddSeconds(-10);
        Assert.Equal(DateTimeOffset.MaxValue, SessionTimeoutPolicy.PolicyEnd(start, 900));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeStore : ISessionStore
    {
        public Task<WeeklyStatsSnapshot> GetWeeklyStatsAsync(Guid ownerId, DateOnly first, DateOnly last,
            CancellationToken ct) => throw new NotSupportedException();
        public Task<SessionHistorySlice> ListSessionsAsync(Guid ownerId, SessionHistoryFilter filter,
            SessionHistoryPosition? after, CancellationToken ct) => throw new NotSupportedException();
        public Task<(SaveSessionNotesOutcome Outcome, SessionNotes? Notes)> TrySaveNotesAsync(
            Guid ownerId, Guid sessionId, SaveSessionNotes command, CancellationToken ct) =>
            throw new NotSupportedException();
        public int ClosedCount;
        public DateTimeOffset ReceivedNow;
        public int ReceivedBatchSize;

        public Task<int> CloseExpiredActiveSessionsAsync(DateTimeOffset now, int batchSize, CancellationToken ct)
        {
            ReceivedNow = now;
            ReceivedBatchSize = batchSize;
            return Task.FromResult(ClosedCount);
        }

        public Task<int?> GetDefaultSessionMinutesAsync(Guid ownerId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<ActiveSessionSnapshot?> GetActiveSessionAsync(Guid ownerId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<SessionReadSnapshot?> GetSessionAsync(Guid ownerId, Guid sessionId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<(StartSessionOutcome Outcome, Session? Session, Guid ActiveSessionId)> TryStartAsync(
            Guid ownerId, Guid workItemId, int plannedSeconds, DateTimeOffset startedAt, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<(EndSessionOutcome Outcome, Session? Session)> TryEndSessionAsync(Guid ownerId,
            Guid sessionId, SessionStatus status, TimeProvider clock, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<(RecordEventsOutcome Outcome, int InsertedCount)> TryRecordEventsAsync(Guid ownerId,
            Guid sessionId, IReadOnlyList<(SessionEventData Event, DateTimeOffset ServerTs, bool IsSuspicious)> batch,
            CancellationToken ct) => throw new NotSupportedException();
    }
}
