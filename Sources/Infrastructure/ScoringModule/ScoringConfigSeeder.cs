using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.ScoringModule;

public static class ScoringConfigSeeder
{
    public static async Task SeedAsync(FocusDbContext db, CancellationToken cancellationToken)
    {
        foreach (var entry in ScoringConfigDefaults.Entries)
        {
            var id = Guid.CreateVersion7();
            var now = DateTimeOffset.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO config_entries (id, key, value, value_type, description, created_at, updated_at)
                VALUES ({id}, {entry.Key}, {entry.Value}, {entry.ValueType}, {entry.Description}, {now}, {now})
                ON CONFLICT (key) DO NOTHING
                """, cancellationToken);
        }
    }
}
