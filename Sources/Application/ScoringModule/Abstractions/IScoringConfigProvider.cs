using Application.ScoringModule.Contracts;

namespace Application.ScoringModule.Abstractions;

public interface IScoringConfigProvider
{
    ValueTask<ScoringConfig> GetAsync(CancellationToken cancellationToken = default);

    // A caller with an open transaction can supply a loader that uses the
    // same connection; implementations must not hold a cache lock over I/O.
    ValueTask<ScoringConfig> GetAsync(Func<CancellationToken, ValueTask<ScoringConfig>> loader,
        CancellationToken cancellationToken = default);
}
