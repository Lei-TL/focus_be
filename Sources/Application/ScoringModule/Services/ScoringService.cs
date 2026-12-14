using Application.ScoringModule.Abstractions;
using Application.ScoringModule.Contracts;
using Domain.Enums;

namespace Application.ScoringModule.Services;

public sealed class ScoringService : IScoringService
{
    private const int MaxPauseSeconds = 300;

    public ScoringResult Score(ScoringInput input, ScoringConfig config)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(config);
        ValidateConfig(config);

        var flags = ScoringFlags.None;
        if (input.Events.Any(e => e.IsSuspicious)) flags |= ScoringFlags.SuspiciousTimestamp;
        if (input.Events.Any(e => e.ClientTs < input.StartedAtServer || e.ClientTs > input.EndedAtServer))
            flags |= ScoringFlags.OutOfRangeEvent;
        var events = input.Events.Where(e => e.ClientTs >= input.StartedAtServer && e.ClientTs <= input.EndedAtServer)
            .OrderBy(e => e.ClientTs).ThenBy(e => e.ServerTs).ThenBy(e => e.ClientEventId).ToArray();

        if (events.GroupBy(e => e.ClientTs).Any(g =>
            g.Any(e => e.Type == EventType.Foreground) &&
            g.Any(e => e.Type is EventType.Background or EventType.Killed)))
            flags |= ScoringFlags.AmbiguousEventOrder;

        var pauseIntervals = ExtractCappedPauseIntervals(events, input.EndedAtServer);
        long totalPausedTicks = 0;
        foreach (var pause in pauseIntervals) totalPausedTicks += (pause.End - pause.Start).Ticks;
        int pausedSeconds = (int)(totalPausedTicks / TimeSpan.TicksPerSecond);

        int gross = Math.Max(0, input.GrossSeconds);
        int activeGross = Math.Max(0, gross - pausedSeconds);
        var heartbeats = events.Where(e => e.Type == EventType.Heartbeat).ToArray();
        int expected = activeGross / 30;
        if (heartbeats.Length < expected) flags |= ScoringFlags.IncompleteHeartbeat;
        if (heartbeats.Length == 0)
            return new ScoringResult(0, 0, false, flags | ScoringFlags.MissingHeartbeat);

        long elapsedTicks = Math.Max(0, (input.EndedAtServer - input.StartedAtServer).Ticks);
        long gapTicks = 0;
        long thresholdTicks = (long)config.GapThresholdSeconds * TimeSpan.TicksPerSecond;
        var previous = input.StartedAtServer;
        foreach (var heartbeat in heartbeats)
        {
            var activeGap = Math.Max(0, (heartbeat.ClientTs - previous).Ticks - OverlapTicks(previous, heartbeat.ClientTs, pauseIntervals));
            if (activeGap > thresholdTicks) gapTicks += activeGap;
            previous = heartbeat.ClientTs;
        }
        var lastActiveGap = Math.Max(0, (input.EndedAtServer - previous).Ticks - OverlapTicks(previous, input.EndedAtServer, pauseIntervals));
        if (lastActiveGap > thresholdTicks) gapTicks += lastActiveGap;
        var effectiveTicks = Math.Max(0, elapsedTicks - totalPausedTicks - gapTicks);
        int effective = (int)Math.Min(activeGross, effectiveTicks / TimeSpan.TicksPerSecond);

        bool foreground = true;
        long foregroundTicks = 0;
        int backgroundCount = 0;
        previous = input.StartedAtServer;
        foreach (var e in events)
        {
            if (foreground)
            {
                foregroundTicks += Math.Max(0, (e.ClientTs - previous).Ticks - OverlapTicks(previous, e.ClientTs, pauseIntervals));
            }
            previous = e.ClientTs;
            switch (e.Type)
            {
                case EventType.Foreground: foreground = true; break;
                case EventType.Background:
                    if (foreground && !IsWithinPause(e.ClientTs, pauseIntervals)) backgroundCount++;
                    foreground = false;
                    break;
                case EventType.Killed: foreground = false; break;
            }
        }
        if (foreground)
        {
            foregroundTicks += Math.Max(0, (input.EndedAtServer - previous).Ticks - OverlapTicks(previous, input.EndedAtServer, pauseIntervals));
        }
        double foregroundRatio = activeGross == 0 ? 0 : Math.Clamp((double)foregroundTicks / TimeSpan.TicksPerSecond / activeGross, 0, 1);
        double continuity = Math.Min((double)heartbeats.Length / Math.Max(1, expected), 1);
        double penalty = Math.Min((double)backgroundCount / config.BackgroundCapCount, 1);
        double quality = Math.Clamp(config.W1 * continuity + config.W2 * foregroundRatio + config.W3 * (1 - penalty), 0, 1);
        bool valid = input.Status == SessionStatus.Completed && activeGross >= config.MinSessionSeconds;
        return new ScoringResult(effective, quality, valid, flags);
    }

    private static List<(DateTimeOffset Start, DateTimeOffset End)> ExtractCappedPauseIntervals(
        ScoringEvent[] events, DateTimeOffset endedAtServer)
    {
        var intervals = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        long remainingBudgetTicks = (long)MaxPauseSeconds * TimeSpan.TicksPerSecond;
        DateTimeOffset? pauseStart = null;

        foreach (var e in events)
        {
            if (e.Type == EventType.Paused && pauseStart is null && remainingBudgetTicks > 0)
            {
                pauseStart = e.ClientTs;
            }
            else if (e.Type == EventType.Resumed && pauseStart is not null)
            {
                var used = Math.Min(Math.Max(0, (e.ClientTs - pauseStart.Value).Ticks), remainingBudgetTicks);
                if (used > 0)
                {
                    intervals.Add((pauseStart.Value, pauseStart.Value.AddTicks(used)));
                    remainingBudgetTicks -= used;
                }
                pauseStart = null;
            }
        }

        if (pauseStart is not null && remainingBudgetTicks > 0)
        {
            var used = Math.Min(Math.Max(0, (endedAtServer - pauseStart.Value).Ticks), remainingBudgetTicks);
            if (used > 0) intervals.Add((pauseStart.Value, pauseStart.Value.AddTicks(used)));
        }

        return intervals;
    }

    private static long OverlapTicks(DateTimeOffset start, DateTimeOffset end,
        List<(DateTimeOffset Start, DateTimeOffset End)> intervals)
    {
        if (intervals.Count == 0 || end <= start) return 0;
        long total = 0;
        foreach (var pause in intervals)
        {
            var from = start > pause.Start ? start : pause.Start;
            var to = end < pause.End ? end : pause.End;
            if (to > from) total += (to - from).Ticks;
        }
        return total;
    }

    private static bool IsWithinPause(DateTimeOffset at, List<(DateTimeOffset Start, DateTimeOffset End)> intervals)
    {
        foreach (var pause in intervals)
        {
            if (at >= pause.Start && at <= pause.End) return true;
        }
        return false;
    }

    private static void ValidateConfig(ScoringConfig config)
    {
        static bool Weight(double value) => double.IsFinite(value) && value is >= 0 and <= 1;
        if (config.GapThresholdSeconds <= 0 || config.BackgroundCapCount <= 0 ||
            config.MinSessionSeconds <= 0 || config.DailyValidCapSeconds <= 0 ||
            !Weight(config.W1) || !Weight(config.W2) || !Weight(config.W3) ||
            Math.Abs(config.W1 + config.W2 + config.W3 - 1) > 1e-9 ||
            config.TypeWeights is null || Enum.GetValues<TaskType>().Any(t =>
                !config.TypeWeights.TryGetValue(t, out var w) || !double.IsFinite(w) || w < 0 ||
                w > double.MaxValue / int.MaxValue / 2d))
            throw new ArgumentException("Invalid scoring configuration.", nameof(config));
    }
}
