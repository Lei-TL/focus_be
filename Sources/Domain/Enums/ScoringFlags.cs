namespace Domain.Enums;

[Flags]
public enum ScoringFlags
{
    None = 0,
    MissingHeartbeat = 1,
    IncompleteHeartbeat = 2,
    OutOfRangeEvent = 4,
    AmbiguousEventOrder = 8,
    SuspiciousTimestamp = 16
}
