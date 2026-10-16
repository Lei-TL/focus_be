using Domain.Entities.SessionModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
namespace Infrastructure.Persistence.Configurations.SessionModule;
public sealed class ActivityEventConfiguration : IEntityTypeConfiguration<ActivityEvent>
{
    public void Configure(EntityTypeBuilder<ActivityEvent> b)
    {
        b.ToTable("activity_events");
        b.HasIndex(x => new { x.SessionId, x.ClientEventId }).IsUnique();
        b.HasIndex(x => new { x.SessionId, x.ServerTs });
        b.HasOne(x => x.Session).WithMany(x => x.Events)
            .HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Restrict);
    }
}
