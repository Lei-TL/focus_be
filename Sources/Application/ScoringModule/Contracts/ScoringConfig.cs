using Domain.Enums;

namespace Application.ScoringModule.Contracts;

public sealed record ScoringConfig(int GapThresholdSeconds, double W1, double W2, double W3,
    IReadOnlyDictionary<TaskType, double> TypeWeights, int MinSessionSeconds,
    int DailyValidCapSeconds, int BackgroundCapCount);
