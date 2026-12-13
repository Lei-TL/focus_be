using Application.SessionModule.Abstractions;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using Domain.Entities.SessionModule;
using Domain.Enums;
using Xunit;
namespace Focus.Tests;

public sealed class SessionEventsApplicationTests
{
    private readonly FakeStore store = new();
    private SessionApplicationService Service(TimeProvider clock) => new(store, clock);

    [Fact]
    public async Task RecordEvents_maps_counts_and_outcomes()
    {
        var events = new List<SessionEventData> {
            new(EventType.Heartbeat, EventSource.Device, DateTimeOffset.UtcNow, Guid.CreateVersion7())
        };
        store.Recorded = (RecordEventsOutcome.Recorded, 1);
        var (outcome, counts) = await Service(TimeProvider.System).RecordEventsAsync(
            Guid.CreateVersion7(), Guid.CreateVersion7(), events, default);
        Assert.Equal(RecordEventsOutcome.Recorded, outcome);
        Assert.Equal(new RecordedEvents(1, 1, 0), counts);
        Assert.Equal(events, store.RecordedBatch.Select(x => x.Event).ToList());

        store.Recorded = (RecordEventsOutcome.SessionClosed, 0);
        var closed = await Service(TimeProvider.System).RecordEventsAsync(
            Guid.CreateVersion7(), Guid.CreateVersion7(), events, default);
        Assert.Equal(RecordEventsOutcome.SessionClosed, closed.Outcome);
        Assert.Null(closed.Counts);
    }

    [Theory]
    [InlineData(-300, false)]
    [InlineData(300, false)]
    [InlineData(-301, true)]
    [InlineData(301, true)]
    public async Task RecordEvents_flags_suspicious_beyond_300_seconds(int offsetSeconds, bool expected)
    {
        var clock = new FixedClock();
        var events = new List<SessionEventData> {
            new(EventType.Heartbeat, EventSource.Device,
                FixedClock.Now.AddSeconds(offsetSeconds), Guid.CreateVersion7())
        };
        store.Recorded = (RecordEventsOutcome.Recorded, 1);
        await Service(clock).RecordEventsAsync(
            Guid.CreateVersion7(), Guid.CreateVersion7(), events, default);
        Assert.Equal(expected, Assert.Single(store.RecordedBatch).IsSuspicious);
    }

    // Ngày cố định cho assertion thuần chuyển đổi offset (không so với Now) nên không hỏng theo thời gian.
    [Theory]
    [InlineData(7)]
    [InlineData(-5)]
    [InlineData(0)]
    public void FromRaw_normalises_client_ts_offset_to_utc(int offsetHours)
    {
        var withOffset = new DateTimeOffset(2026, 11, 2, 10, 12, 23, TimeSpan.FromHours(offsetHours));
        var mapped = SessionEventData.FromRaw("Heartbeat", "Device", withOffset, Guid.CreateVersion7());
        // Npgsql chỉ nhận offset 0 cho timestamptz; offset lạ từng làm 500.
        Assert.Equal(TimeSpan.Zero, mapped.ClientTs.Offset);
        // Instant giữ nguyên: DateTimeOffset so sánh theo thời điểm tuyệt đối.
        Assert.Equal(withOffset, mapped.ClientTs);
    }

    private sealed class FixedClock : TimeProvider
    {
        public static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-09-22T00:00:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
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
        public Task<int?> GetDefaultSessionMinutesAsync(Guid ownerId, CancellationToken ct) =>
            Task.FromResult<int?>(50);
        public Task<ActiveSessionSnapshot?> GetActiveSessionAsync(Guid ownerId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<SessionReadSnapshot?> GetSessionAsync(Guid ownerId, Guid sessionId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<(StartSessionOutcome Outcome, Session? Session, Guid ActiveSessionId)> TryStartAsync(
            Guid ownerId, Guid workItemId, int plannedSeconds, DateTimeOffset startedAt, CancellationToken ct) =>
            throw new NotSupportedException();
        public List<(SessionEventData Event, DateTimeOffset ServerTs, bool IsSuspicious)> RecordedBatch = [];
        public (RecordEventsOutcome Outcome, int Inserted) Recorded = (RecordEventsOutcome.Recorded, 0);
        public Task<(RecordEventsOutcome Outcome, int InsertedCount)> TryRecordEventsAsync(Guid ownerId,
            Guid sessionId, IReadOnlyList<(SessionEventData Event, DateTimeOffset ServerTs, bool IsSuspicious)> batch,
            CancellationToken ct)
        {
            RecordedBatch = batch.ToList();
            return Task.FromResult(Recorded);
        }
        public Task<(EndSessionOutcome Outcome, Session? Session)> TryEndSessionAsync(Guid ownerId,
            Guid sessionId, SessionStatus status, TimeProvider clock, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<int> CloseExpiredActiveSessionsAsync(DateTimeOffset now, int batchSize, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
