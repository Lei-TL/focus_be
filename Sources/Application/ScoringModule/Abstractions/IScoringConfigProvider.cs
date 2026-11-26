using Application.ScoringModule.Contracts;

namespace Application.ScoringModule.Abstractions;

public interface IScoringConfigProvider
{
    ValueTask<ScoringConfig> GetAsync(CancellationToken cancellationToken = default);
}
