using Application.ScoringModule.Abstractions;
using Application.ScoringModule.Contracts;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.ScoringModule;

public sealed class ScoringConfigProvider(IServiceScopeFactory scopes, TimeProvider clock) : IScoringConfigProvider
{
    private readonly SemaphoreSlim mutex = new(1, 1);
    private ScoringConfig? snapshot;
    private long loadedAt;

    public async ValueTask<ScoringConfig> GetAsync(CancellationToken cancellationToken = default)
    {
        await mutex.WaitAsync(cancellationToken);
        try
        {
            if (snapshot is not null && clock.GetElapsedTime(loadedAt) < TimeSpan.FromSeconds(60))
                return snapshot;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var entries = await db.ConfigEntries.AsNoTracking().ToDictionaryAsync(x => x.Key, cancellationToken);
            foreach (var expected in ScoringConfigDefaults.Entries)
                if (!entries.TryGetValue(expected.Key, out var entry) || entry.ValueType != expected.ValueType)
                    throw new InvalidOperationException($"Invalid scoring configuration type: {expected.Key}");
            var parsed = ScoringConfigParser.Parse(entries.ToDictionary(x => x.Key, x => x.Value.Value));
            snapshot = parsed;
            loadedAt = clock.GetTimestamp();
            return parsed;
        }
        finally { mutex.Release(); }
    }
}
