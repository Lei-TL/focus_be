using Domain.Entities.SessionModule;
using Domain.Entities.WorkItemModule;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Focus.Tests;

public sealed class ScoringSchemaTests
{
    [Fact]
    public void Model_has_scoring_storage_with_nullable_credit_and_local_day()
    {
        var options = new DbContextOptionsBuilder<FocusDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options;
        using var db = new FocusDbContext(options);
        var session = db.Model.FindEntityType(typeof(Session))!;
        Assert.NotNull(session.FindProperty("EffectiveSeconds"));
        Assert.NotNull(session.FindProperty("QualityScore"));
        Assert.NotNull(session.FindProperty("GrowthDelta"));
        Assert.True(session.FindProperty("CreditedSeconds")!.IsNullable);
        Assert.True(session.FindProperty("ScoringLocalDate")!.IsNullable);
        Assert.NotNull(session.FindProperty("ScoringStatus"));
        Assert.NotNull(session.FindProperty("ScoringFlags"));
        Assert.NotNull(db.Model.FindEntityType(typeof(WorkItem))!.FindProperty("ActualSeconds"));
    }
}
