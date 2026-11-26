using Domain.Enums;

namespace Application.ScoringModule.Contracts;

public sealed record ScoringResult(int EffectiveSeconds, double QualityScore,
    bool IsValidSession, ScoringFlags Flags);
