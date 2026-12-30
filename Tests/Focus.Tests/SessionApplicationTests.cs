using Application.SessionModule.Abstractions;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using Domain.Entities.SessionModule;
using Domain.Enums;
using Xunit;
namespace Focus.Tests;

public sealed class SessionApplicationTests
{
    private readonly FakeStore store = new();
    private SessionApplicationService Service(TimeProvider clock) => new(store, clock);

    [Fact]
    public async Task Start_uses_default_session_minutes_when_planned_missing()
    {
        store.DefaultMinutes = 45;
        var (outcome, detail, _) = await Service(TimeProvider.System)
            .StartAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), null, default);

        Assert.Equal(StartSessionOutcome.Started, outcome);
        Assert.NotNull(detail);
        Assert.Equal(2700, detail.PlannedSeconds);
        Assert.Equal(2700, store.StartedPlanned);
        Assert.Equal("Active", detail.Status);
    }

    [Fact]
    public async Task Start_prefers_explicit_planned_and_maps_outcomes()
    {
        store.Outcome = (StartSessionOutcome.WorkItemNotOpen, null, Guid.Empty);
        var (outcome, detail, active) = await Service(TimeProvider.System)
            .StartAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), 900, default);
        Assert.Equal(StartSessionOutcome.WorkItemNotOpen, outcome);
        Assert.Null(detail);
        Assert.Equal(Guid.Empty, active);

        var existing = Guid.CreateVersion7();
        store.Outcome = (StartSessionOutcome.ActiveSessionExists, null, existing);
        var second = await Service(TimeProvider.System)
            .StartAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), 900, default);
        Assert.Equal(existing, second.ActiveSessionId);
    }

    [Fact]
    public async Task Current_maps_snapshot_and_stamps_server_now_after_query()
    {
        var sessionId = Guid.CreateVersion7();
        var workItemId = Guid.CreateVersion7();
        var started = new DateTimeOffset(2026, 9, 22, 8, 0, 0, TimeSpan.Zero);
        var now = started.AddMinutes(10);
        store.Active = new ActiveSessionSnapshot(sessionId, workItemId, started, 3000, SessionStatus.Active);

        var current = await Service(new FixedClock(now)).GetCurrentAsync(Guid.CreateVersion7(), default);

        Assert.NotNull(current);
        Assert.Equal(sessionId, current.SessionId);
        Assert.Equal(workItemId, current.WorkItemId);
        Assert.Equal("Active", current.Status);
        Assert.Equal(started, current.ServerStartTime);
        Assert.Equal(3000, current.PlannedSeconds);
        Assert.Equal(now, current.ServerNow);
    }

    [Fact]
    public async Task Current_returns_null_when_no_active_session()
    {
        store.Active = null;
        Assert.Null(await Service(TimeProvider.System).GetCurrentAsync(Guid.CreateVersion7(), default));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Stale_clear_cannot_replay_an_unrelated_quick_note(int currentContextVersion)
    {
        var current = new SessionNotes("Other device", null, null, 1, currentContextVersion);
        var command = new SaveSessionNotes(0, 0, null, null, NoteText.From(null));
        var result = SessionNotesPolicy.Resolve(command, current, SessionStatus.Completed, true, "Keep this step");
        Assert.Null(result);
    }

    [Fact]
    public async Task Detail_maps_active_with_null_end_and_gross()
    {
        var sessionId = Guid.CreateVersion7();
        var workItemId = Guid.CreateVersion7();
        var started = new DateTimeOffset(2026, 9, 22, 8, 0, 0, TimeSpan.Zero);
        // DB GrossSeconds non-null default 0 cho Active; DTO phải là null.
        store.Read = new SessionReadSnapshot(sessionId, workItemId, SessionStatus.Active,
            started, null, 3000, 0, new SessionNotes("Quick", null, null, 1, 2));

        var read = await Service(new FixedClock(started.AddMinutes(10)))
            .GetSessionAsync(Guid.CreateVersion7(), sessionId, default);

        Assert.NotNull(read);
        Assert.Equal(sessionId, read.SessionId);
        Assert.Equal(workItemId, read.WorkItemId);
        Assert.Equal("Active", read.Status);
        Assert.Equal(started, read.ServerStartTime);
        Assert.Null(read.ServerEndTime);
        Assert.Null(read.GrossSeconds);
        Assert.Equal(store.Read.Notes, read.Notes);
        Assert.Equal(3000, read.PlannedSeconds);
    }

    [Fact]
    public async Task Detail_maps_closed_keeping_persisted_end_and_zero_gross()
    {
        var sessionId = Guid.CreateVersion7();
        var started = new DateTimeOffset(2026, 9, 22, 8, 0, 0, TimeSpan.Zero);
        var ended = started.AddSeconds(20);
        store.Read = new SessionReadSnapshot(sessionId, Guid.CreateVersion7(), SessionStatus.Cancelled,
            started, ended, 1800, 0, new SessionNotes(null, null, null, 0, 0));

        var read = await Service(TimeProvider.System)
            .GetSessionAsync(Guid.CreateVersion7(), sessionId, default);

        Assert.NotNull(read);
        Assert.Equal("Cancelled", read.Status);
        Assert.Equal(ended, read.ServerEndTime);
        Assert.Equal(0, read.GrossSeconds);
        Assert.Equal(1800, read.PlannedSeconds);
    }

    [Fact]
    public async Task Detail_returns_null_when_store_has_no_owned_session()
    {
        store.Read = null;
        Assert.Null(await Service(TimeProvider.System)
            .GetSessionAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), default));
    }

    [Theory]
    [InlineData(100.0, 100)]
    [InlineData(61.9, 61)]
    [InlineData(0.5, 0)]
    [InlineData(0.0, 0)]
    public void Timing_floors_elapsed_seconds(double elapsedSeconds, int expected)
    {
        var started = new DateTimeOffset(2026, 9, 22, 0, 0, 0, TimeSpan.Zero);
        var (endedAt, gross) = SessionTiming.Finish(started, started.AddSeconds(elapsedSeconds));
        Assert.Equal(expected, gross);
        Assert.True(endedAt >= started);
    }

    [Fact]
    public void Timing_uses_start_when_clock_runs_backward()
    {
        var started = new DateTimeOffset(2026, 9, 22, 0, 0, 10, TimeSpan.Zero);
        var (endedAt, gross) = SessionTiming.Finish(started, started.AddSeconds(-5));
        Assert.Equal(started, endedAt);
        Assert.Equal(0, gross);
    }

    [Fact]
    public void Timing_clamps_gross_beyond_int32()
    {
        var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var (_, gross) = SessionTiming.Finish(started, new DateTimeOffset(9999, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(int.MaxValue, gross);
    }

    [Fact]
    public async Task End_maps_outcomes_and_uses_stored_detail()
    {
        store.Ended = (EndSessionOutcome.Ended, new Session {
            Status = SessionStatus.Completed, StartedAtServer = DateTimeOffset.UtcNow,
            EndedAtServer = DateTimeOffset.UtcNow, PlannedSeconds = 1800, GrossSeconds = 61
        });
        var (outcome, detail) = await Service(TimeProvider.System).EndSessionAsync(
            Guid.CreateVersion7(), Guid.CreateVersion7(), SessionStatus.Completed, default);
        Assert.Equal(EndSessionOutcome.Ended, outcome);
        Assert.NotNull(detail);
        Assert.Equal("Completed", detail.Status);
        Assert.Equal(61, detail.GrossSeconds);

        store.Ended = (EndSessionOutcome.AlreadyClosed, new Session {
            Status = SessionStatus.Cancelled, StartedAtServer = DateTimeOffset.UtcNow,
            EndedAtServer = DateTimeOffset.UtcNow, PlannedSeconds = 1800, GrossSeconds = 10
        });
        var retry = await Service(TimeProvider.System).EndSessionAsync(
            Guid.CreateVersion7(), Guid.CreateVersion7(), SessionStatus.Completed, default);
        Assert.Equal(EndSessionOutcome.AlreadyClosed, retry.Outcome);
        Assert.Equal("Cancelled", retry.Detail!.Status);

        store.Ended = (EndSessionOutcome.SessionNotFound, null);
        var missing = await Service(TimeProvider.System).EndSessionAsync(
            Guid.CreateVersion7(), Guid.CreateVersion7(), SessionStatus.Completed, default);
        Assert.Equal(EndSessionOutcome.SessionNotFound, missing.Outcome);
        Assert.Null(missing.Detail);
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
        public int? DefaultMinutes = 50;
        public int StartedPlanned;
        public ActiveSessionSnapshot? Active;
        public Task<ActiveSessionSnapshot?> GetActiveSessionAsync(Guid ownerId, CancellationToken ct) =>
            Task.FromResult(Active);
        public SessionReadSnapshot? Read;
        public Task<SessionReadSnapshot?> GetSessionAsync(Guid ownerId, Guid sessionId, CancellationToken ct) =>
            Task.FromResult(Read);
        public (StartSessionOutcome Outcome, Session? Session, Guid ActiveId) Outcome =
            (StartSessionOutcome.Started, new Session(), Guid.Empty);
        public Task<int?> GetDefaultSessionMinutesAsync(Guid ownerId, CancellationToken ct) =>
            Task.FromResult(DefaultMinutes);
        public Task<(StartSessionOutcome Outcome, Session? Session, Guid ActiveSessionId)> TryStartAsync(
            Guid ownerId, Guid workItemId, int plannedSeconds, TimeProvider clock, CancellationToken ct)
        {
            StartedPlanned = plannedSeconds;
            if (Outcome.Session is not null)
            {
                Outcome.Session.PlannedSeconds = plannedSeconds;
                Outcome.Session.StartedAtServer = clock.GetUtcNow();
            }
            return Task.FromResult(Outcome);
        }
        public Task<(RecordEventsOutcome Outcome, int InsertedCount)> TryRecordEventsAsync(Guid ownerId,
            Guid sessionId, IReadOnlyList<(SessionEventData Event, DateTimeOffset ServerTs, bool IsSuspicious)> batch,
            CancellationToken ct) => throw new NotSupportedException();
        public (EndSessionOutcome Outcome, Session? Session) Ended =
            (EndSessionOutcome.Ended, new Session());
        public Task<(EndSessionOutcome Outcome, Session? Session)> TryEndSessionAsync(Guid ownerId,
            Guid sessionId, SessionStatus status, TimeProvider clock, CancellationToken ct) =>
            Task.FromResult(Ended);
        public Task<int> CloseExpiredActiveSessionsAsync(DateTimeOffset now, int batchSize, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
