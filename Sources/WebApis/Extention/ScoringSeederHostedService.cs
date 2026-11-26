using Infrastructure.Persistence;
using Infrastructure.ScoringModule;

namespace WebApis.Extention;

public sealed class ScoringSeederHostedService(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        await ScoringConfigSeeder.SeedAsync(scope.ServiceProvider.GetRequiredService<FocusDbContext>(), cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
