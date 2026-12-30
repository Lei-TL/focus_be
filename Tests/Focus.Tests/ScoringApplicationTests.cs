using Application.ScoringModule.Contracts;
using Application.ScoringModule.Services;
using Domain.Enums;
using Xunit;

namespace Focus.Tests;

public sealed class ScoringApplicationTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static ScoringConfig Config() => new(90, .4, .4, .2,
        Enum.GetValues<TaskType>().ToDictionary(x => x, _ => 1d), 300, 28800, 10);
    private static ScoringEvent Event(double at, EventType type = EventType.Heartbeat, bool suspicious = false,
        int id = 1, double? received = null) => new(Start.AddSeconds(at), Start.AddSeconds(received ?? at),
        Guid.Parse($"00000000-0000-0000-0000-{id:000000000000}"), type, suspicious);
    private static ScoringResult Score(double elapsed, int gross, ScoringEvent[] events,
        SessionStatus status = SessionStatus.Completed, ScoringConfig? config = null) =>
        new ScoringService().Score(new ScoringInput(Start, Start.AddSeconds(elapsed), gross,
            status, TaskType.Coding, events), config ?? Config());

    [Theory]
    [InlineData(0)]
    [InlineData(299)]
    public void No_heartbeat_always_yields_zero_and_marks_missing(int seconds)
    {
        var result = Score(seconds, seconds, []);
        Assert.Equal(0, result.EffectiveSeconds);
        Assert.Equal(0, result.QualityScore);
        Assert.False(result.IsValidSession);
        Assert.True(result.Flags.HasFlag(ScoringFlags.MissingHeartbeat));
        Assert.Equal(seconds >= 30, result.Flags.HasFlag(ScoringFlags.IncompleteHeartbeat));
    }

    [Fact]
    public void Regular_heartbeats_for_fifty_minutes_count_full_duration_and_quality()
    {
        var events = Enumerable.Range(1, 100).Select(i => Event(i * 30, id: i)).ToArray();
        var result = Score(3000, 3000, events);
        Assert.Equal(3000, result.EffectiveSeconds);
        Assert.Equal(1, result.QualityScore, 10);
        Assert.True(result.IsValidSession);
        Assert.Equal(ScoringFlags.None, result.Flags);
    }

    [Theory]
    [InlineData(90, 120)]
    [InlineData(90.001, 29)]
    public void Gap_threshold_is_strict_and_fractional_seconds_are_floored_once(double heartbeat, int expected)
    {
        Assert.Equal(expected, Score(120, 120, [Event(heartbeat)]).EffectiveSeconds);
    }

    [Fact]
    public void Fractional_elapsed_is_subtracted_before_flooring()
    {
        Assert.Equal(10, Score(100.9, 100, [Event(10.8)]).EffectiveSeconds);
    }

    [Fact]
    public void Fractional_gaps_are_summed_before_the_final_floor()
    {
        // 201.0 - 90.6 - 100.6 = 9.8 seconds, not 11 from truncating each gap.
        Assert.Equal(9, Score(201, 201, [Event(9.8), Event(100.4, id: 2)]).EffectiveSeconds);
    }

    [Fact]
    public void Long_missing_gap_removes_the_whole_gap()
    {
        var events = Enumerable.Range(1, 5).Select(i => Event(i * 30, id: i))
            .Concat(Enumerable.Range(1, 5).Select(i => Event(1350 + i * 30, id: i + 5))).ToArray();
        Assert.Equal(270, Score(1500, 1500, events).EffectiveSeconds);
    }

    [Fact]
    public void Excluded_suspicious_event_sets_both_flags_without_contributing_heartbeat()
    {
        var result = Score(300, 300, [Event(-1, suspicious: true)]);
        Assert.True(result.Flags.HasFlag(ScoringFlags.OutOfRangeEvent | ScoringFlags.SuspiciousTimestamp));
        Assert.True(result.Flags.HasFlag(ScoringFlags.MissingHeartbeat));
        Assert.True(result.Flags.HasFlag(ScoringFlags.IncompleteHeartbeat));
    }

    [Fact]
    public void Conflicting_simultaneous_state_events_are_flagged_and_order_is_deterministic()
    {
        ScoringEvent[] events = [Event(60, EventType.Heartbeat), Event(90, EventType.Background, id: 2),
            Event(90, EventType.Foreground, id: 3), Event(120, EventType.Killed, id: 4)];
        var one = Score(300, 300, events);
        var two = Score(300, 300, events.Reverse().ToArray());
        Assert.Equal(one, two);
        Assert.True(one.Flags.HasFlag(ScoringFlags.AmbiguousEventOrder));
        Assert.Equal(.38, one.QualityScore, 10);
    }

    [Theory]
    [InlineData(299, SessionStatus.Completed, false)]
    [InlineData(300, SessionStatus.Completed, true)]
    [InlineData(300, SessionStatus.Cancelled, false)]
    public void Validity_depends_on_status_duration_and_heartbeat(int gross, SessionStatus status, bool expected)
    {
        var result = Score(gross, gross, [Event(1)], status);
        Assert.Equal(expected, result.IsValidSession);
        Assert.True(result.QualityScore > 0);
    }

    [Fact]
    public void Invalid_config_and_reverse_time_do_not_produce_invalid_numbers()
    {
        Assert.Throws<ArgumentException>(() => Score(300, 300, [Event(30)], config: Config() with { BackgroundCapCount = 0 }));
        var reverse = Score(-1, 0, [Event(0)]);
        Assert.Equal(0, reverse.EffectiveSeconds);
        Assert.Equal(0, reverse.QualityScore);
    }

    [Fact]
    public void Settings_snapshot_controls_gap_penalty_minimum_and_all_three_weights()
    {
        ScoringEvent[] events = [Event(30), Event(60, EventType.Background, id: 2),
            Event(120, EventType.Foreground, id: 3), Event(180, id: 4)];
        var baseline = Score(300, 300, events);
        Assert.Equal(30, baseline.EffectiveSeconds);
        Assert.Equal(.58, baseline.QualityScore, 10);
        Assert.Equal(300, Score(300, 300, events, config: Config() with { GapThresholdSeconds = 150 }).EffectiveSeconds);
        Assert.Equal(.56, Score(300, 300, events, config: Config() with { BackgroundCapCount = 5 }).QualityScore, 10);
        Assert.False(Score(300, 300, events, config: Config() with { MinSessionSeconds = 301 }).IsValidSession);
        Assert.Equal(.8, Score(300, 300, events, config: Config() with { W1 = 0, W2 = 1, W3 = 0 }).QualityScore, 10);
        Assert.Equal(.2, Score(300, 300, events, config: Config() with { W1 = 1, W2 = 0, W3 = 0 }).QualityScore, 10);
        Assert.Equal(.9, Score(300, 300, events, config: Config() with { W1 = 0, W2 = 0, W3 = 1 }).QualityScore, 10);
    }

    [Fact]
    public void Repeated_background_and_killed_do_not_add_transitions_and_tied_background_states_are_unambiguous()
    {
        ScoringEvent[] events = [Event(0), Event(30, EventType.Background, id: 2),
            Event(30, EventType.Killed, id: 3), Event(60, EventType.Background, id: 4),
            Event(90, EventType.Foreground, id: 5), Event(120, EventType.Background, id: 6)];
        var result = Score(300, 300, events);
        Assert.False(result.Flags.HasFlag(ScoringFlags.AmbiguousEventOrder));
        // 60 foreground seconds, one heartbeat out of 10, and two foreground→background transitions.
        Assert.Equal(.28, result.QualityScore, 10);
    }

    [Fact]
    public void Endpoint_heartbeats_are_inclusive_and_suspicious_heartbeat_is_still_counted()
    {
        var result = Score(300, 300, [Event(0, suspicious: true), Event(300, id: 2)]);
        Assert.True(result.Flags.HasFlag(ScoringFlags.SuspiciousTimestamp));
        Assert.False(result.Flags.HasFlag(ScoringFlags.MissingHeartbeat));
        Assert.Equal(0, result.EffectiveSeconds);
        Assert.True(result.IsValidSession);
    }

    [Fact]
    public void Very_large_duration_and_custom_type_snapshot_remain_bounded()
    {
        var end = Start.AddSeconds((double)int.MaxValue);
        var result = new ScoringService().Score(new ScoringInput(Start, end, int.MaxValue,
            SessionStatus.Completed, TaskType.Learning, [new ScoringEvent(Start, Start, Guid.NewGuid(), EventType.Heartbeat, false)]), Config());
        Assert.InRange(result.EffectiveSeconds, 0, int.MaxValue);
        Assert.InRange(result.QualityScore, 0, 1);
    }

    [Fact]
    public void Short_pause_within_five_minutes_is_excluded_without_quality_penalty()
    {
        // 10m session with a 3m (180s) pause at 120s..300s -> 7m (420s) active focus.
        var before = Enumerable.Range(1, 4).Select(i => Event(i * 30, id: i));
        var after = Enumerable.Range(1, 10).Select(i => Event(300 + i * 30, id: 100 + i));
        var events = before
            .Append(Event(120, EventType.Paused, id: 50))
            .Append(Event(150, EventType.Background, id: 51))
            .Append(Event(290, EventType.Foreground, id: 52))
            .Append(Event(300, EventType.Resumed, id: 53))
            .Concat(after)
            .ToArray();

        var result = Score(600, 600, events);
        Assert.Equal(420, result.EffectiveSeconds);
        Assert.Equal(1, result.QualityScore, 10);
        Assert.True(result.IsValidSession);
        Assert.Equal(ScoringFlags.None, result.Flags);
    }

    [Fact]
    public void Pause_exceeding_five_minutes_caps_allowance_and_treats_excess_as_gap()
    {
        // 15m (900s) session with a 7m (420s) pause at 120s..540s -> 300s capped pause, 120s excess gap (> 90s threshold).
        var before = Enumerable.Range(1, 4).Select(i => Event(i * 30, id: i));
        var after = Enumerable.Range(1, 12).Select(i => Event(540 + i * 30, id: 100 + i));
        var events = before
            .Append(Event(120, EventType.Paused, id: 50))
            .Append(Event(540, EventType.Resumed, id: 51))
            .Concat(after)
            .ToArray();

        var result = Score(900, 900, events);
        // 900 - 300 (capped pause) - 150 (excess gap from 120s to 570s) = 450
        Assert.Equal(450, result.EffectiveSeconds);
        Assert.True(result.IsValidSession);
    }

    [Fact]
    public void Unclosed_pause_at_session_end_closes_at_end_and_respects_cap()
    {
        // 10m (600s) session, paused at 480s without Resumed -> 120s pause, 480s active.
        var heartbeats = Enumerable.Range(1, 16).Select(i => Event(i * 30, id: i));
        var events = heartbeats.Append(Event(480, EventType.Paused, id: 99)).ToArray();

        var result = Score(600, 600, events);
        Assert.Equal(480, result.EffectiveSeconds);
        Assert.Equal(1, result.QualityScore, 10);
        Assert.True(result.IsValidSession);
    }
}
