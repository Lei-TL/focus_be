using Application.ScoringModule.Abstractions;
using Application.ScoringModule.Contracts;
using Domain.Enums;

namespace Application.ScoringModule.Services;

public sealed class ScoringService : IScoringService
{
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

        int gross = Math.Max(0, input.GrossSeconds);
        var heartbeats = events.Where(e => e.Type == EventType.Heartbeat).ToArray();
        int expected = gross / 30;
        if (heartbeats.Length < expected) flags |= ScoringFlags.IncompleteHeartbeat;
        if (heartbeats.Length == 0)
            return new ScoringResult(0, 0, false, flags | ScoringFlags.MissingHeartbeat);

        long elapsedTicks = Math.Max(0, (input.EndedAtServer - input.StartedAtServer).Ticks);
        long gapTicks = 0;
        var previous = input.StartedAtServer;
        foreach (var heartbeat in heartbeats)
        {
            var gap = heartbeat.ClientTs - previous;
            if (gap.Ticks > (long)config.GapThresholdSeconds * TimeSpan.TicksPerSecond) gapTicks += gap.Ticks;
            previous = heartbeat.ClientTs;
        }
        var lastGap = input.EndedAtServer - previous;
        if (lastGap.Ticks > (long)config.GapThresholdSeconds * TimeSpan.TicksPerSecond) gapTicks += lastGap.Ticks;
        var effectiveTicks = Math.Max(0, elapsedTicks - gapTicks);
        int effective = (int)Math.Min(gross, effectiveTicks / TimeSpan.TicksPerSecond);

        bool foreground = true;
        long foregroundTicks = 0;
        int backgroundCount = 0;
        previous = input.StartedAtServer;
        foreach (var e in events)
        {
            if (foreground) foregroundTicks += (e.ClientTs - previous).Ticks;
            previous = e.ClientTs;
            switch (e.Type)
            {
                case EventType.Foreground: foreground = true; break;
                case EventType.Background:
                    if (foreground) backgroundCount++;
                    foreground = false;
                    break;
                case EventType.Killed: foreground = false; break;
            }
        }
        if (foreground) foregroundTicks += (input.EndedAtServer - previous).Ticks;
        double foregroundRatio = gross == 0 ? 0 : Math.Clamp((double)foregroundTicks / TimeSpan.TicksPerSecond / gross, 0, 1);
        double continuity = Math.Min((double)heartbeats.Length / Math.Max(1, expected), 1);
        double penalty = Math.Min((double)backgroundCount / config.BackgroundCapCount, 1);
        double quality = Math.Clamp(config.W1 * continuity + config.W2 * foregroundRatio + config.W3 * (1 - penalty), 0, 1);
        bool valid = input.Status == SessionStatus.Completed && gross >= config.MinSessionSeconds;
        return new ScoringResult(effective, quality, valid, flags);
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
