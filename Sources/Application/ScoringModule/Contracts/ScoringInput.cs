using Domain.Enums;

namespace Application.ScoringModule.Contracts;

public sealed record ScoringEvent(DateTimeOffset ClientTs, DateTimeOffset ServerTs,
    Guid ClientEventId, EventType Type, bool IsSuspicious);

public sealed record ScoringInput(DateTimeOffset StartedAtServer, DateTimeOffset EndedAtServer,
    int GrossSeconds, SessionStatus Status, TaskType TaskType, IReadOnlyList<ScoringEvent> Events);
