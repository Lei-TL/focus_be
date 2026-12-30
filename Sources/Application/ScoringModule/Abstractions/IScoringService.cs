using Application.ScoringModule.Contracts;

namespace Application.ScoringModule.Abstractions;

public interface IScoringService
{
    ScoringResult Score(ScoringInput input, ScoringConfig config);
}
