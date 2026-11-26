using Domain.Entities.SessionModule;
using Domain.Entities.MonthlyTreeModule;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Focus.Tests;

public sealed class MonthlyTreeSchemaTests
{
    [Fact]
    public void Historical_evidence_is_nullable_and_owner_has_revision()
    {
        var options = new DbContextOptionsBuilder<FocusDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options;
        using var db = new FocusDbContext(options);
        var session = db.Model.FindEntityType(typeof(Session))!;
        Assert.True(session.FindProperty("TreeIsValid")!.IsNullable);
        Assert.True(session.FindProperty("TreeTaskType")!.IsNullable);
        Assert.True(session.FindProperty("TreeBranchAttached")!.IsNullable);
        Assert.NotNull(db.Model.FindEntityType(typeof(MonthlyTree))!.FindProperty("Revision"));
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
