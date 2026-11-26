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

    public ValueTask<ScoringConfig> GetAsync(CancellationToken cancellationToken = default) =>
        GetAsync(LoadFromScopeAsync, cancellationToken);

    public async ValueTask<ScoringConfig> GetAsync(Func<CancellationToken, ValueTask<ScoringConfig>> loader,
        CancellationToken cancellationToken = default)
    {
        await mutex.WaitAsync(cancellationToken);
        try
        {
            if (snapshot is not null && clock.GetElapsedTime(loadedAt) < TimeSpan.FromSeconds(60))
                return snapshot;
        }
        finally { mutex.Release(); }

        // Never hold the cache gate while awaiting a pooled connection. Callers
        // already in a transaction load on their own connection instead.
        var parsed = await loader(cancellationToken);
        await mutex.WaitAsync(cancellationToken);
        try
        {
            if (snapshot is not null && clock.GetElapsedTime(loadedAt) < TimeSpan.FromSeconds(60))
                return snapshot;
            snapshot = parsed;
            loadedAt = clock.GetTimestamp();
            return parsed;
        }
        finally { mutex.Release(); }
    }

    private async ValueTask<ScoringConfig> LoadFromScopeAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
        return await LoadFromDbAsync(db, cancellationToken);
    }

    public static async ValueTask<ScoringConfig> LoadFromDbAsync(FocusDbContext db, CancellationToken cancellationToken)
    {
        var entries = await db.ConfigEntries.AsNoTracking().ToDictionaryAsync(x => x.Key, cancellationToken);
        foreach (var expected in ScoringConfigDefaults.Entries)
            if (!entries.TryGetValue(expected.Key, out var entry) || entry.ValueType != expected.ValueType)
                throw new InvalidOperationException($"Invalid scoring configuration type: {expected.Key}");
        return ScoringConfigParser.Parse(entries.ToDictionary(x => x.Key, x => x.Value.Value));
    }
}
