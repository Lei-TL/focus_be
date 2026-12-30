using Application.ScoringModule.Abstractions;
using Application.ScoringModule.Contracts;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using Domain.Entities.SessionModule;
using Domain.Entities.UserModule;
using Domain.Entities.WorkItemModule;
using Domain.Enums;
using Infrastructure.Persistence;
using Infrastructure.ScoringModule;
using Infrastructure.SessionModule.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
namespace Focus.Tests;

[Trait("Category", "Integration")]
public sealed class ScoringPoolIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Cold_config_reload_does_not_starve_pool_when_two_ends_hold_transactions()
    {
        // Ensure fixture host has run startup seeder, then use a separate two-slot pool.
        _ = fixture.Factory.Services;
        var connection = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { MaxPoolSize = 2, Timeout = 3 }.ConnectionString;
        var services = new ServiceCollection();
        services.AddDbContext<FocusDbContext>(o => o.UseNpgsql(connection));
        await using var root = services.BuildServiceProvider();
        var provider = new ScoringConfigProvider(root.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        var gate = new SimultaneousReload(provider);
        var pairs = new List<(Guid User, Guid Session)>();
        using (var scope = root.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            for (var i = 0; i < 2; i++)
            {
                var user = new User { Email = Guid.NewGuid() + "@test.invalid", DisplayName = "Pool", PasswordHash = "x" };
                var item = new WorkItem { UserId = user.Id, Title = "Pool", Type = TaskType.Coding, Complexity = Complexity.S };
                var session = new Session { UserId = user.Id, WorkItemId = item.Id,
                    StartedAtServer = DateTimeOffset.UtcNow.AddMinutes(-10), PlannedSeconds = 900 };
                db.Users.Add(user); db.WorkItems.Add(item); db.Sessions.Add(session);
                pairs.Add((user.Id, session.Id));
            }
            await db.SaveChangesAsync();
        }
        async Task<EndSessionOutcome> EndOne((Guid User, Guid Session) pair)
        {
            using var scope = root.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FocusDbContext>();
            var service = new SessionApplicationService(new SessionStore(db, gate), TimeProvider.System);
            return (await service.EndSessionAsync(pair.User, pair.Session, SessionStatus.Completed, default)).Outcome;
        }
        var results = await Task.WhenAll(pairs.Select(EndOne)).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.All(results, result => Assert.Equal(EndSessionOutcome.Ended, result));
    }

    private sealed class SimultaneousReload(IScoringConfigProvider inner) : IScoringConfigProvider
    {
        private int entered;
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask<ScoringConfig> GetAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref entered) == 2) ready.TrySetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            return await inner.GetAsync(cancellationToken);
        }
        public async ValueTask<ScoringConfig> GetAsync(Func<CancellationToken, ValueTask<ScoringConfig>> loader,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref entered) == 2) ready.TrySetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            return await inner.GetAsync(loader, cancellationToken);
        }
    }
}
