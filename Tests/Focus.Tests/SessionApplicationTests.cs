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

    private sealed class FakeStore : ISessionStore
    {
        public int? DefaultMinutes = 50;
        public int StartedPlanned;
        public (StartSessionOutcome Outcome, Session? Session, Guid ActiveId) Outcome =
            (StartSessionOutcome.Started, new Session(), Guid.Empty);
        public Task<int?> GetDefaultSessionMinutesAsync(Guid ownerId, CancellationToken ct) =>
            Task.FromResult(DefaultMinutes);
        public Task<(StartSessionOutcome Outcome, Session? Session, Guid ActiveSessionId)> TryStartAsync(
            Guid ownerId, Guid workItemId, int plannedSeconds, DateTimeOffset startedAt, CancellationToken ct)
        {
            StartedPlanned = plannedSeconds;
            if (Outcome.Session is not null)
            {
                Outcome.Session.PlannedSeconds = plannedSeconds;
                Outcome.Session.StartedAtServer = startedAt;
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
