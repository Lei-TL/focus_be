using Domain.Entities.SessionModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
namespace Infrastructure.Persistence.Configurations.SessionModule;
public sealed class SessionConfiguration : IEntityTypeConfiguration<Session>
{
    public void Configure(EntityTypeBuilder<Session> b)
    {
        b.ToTable("sessions", t => t.HasCheckConstraint("ck_sessions_durations",
            "planned_seconds > 0 AND gross_seconds >= 0"));
        // Mỗi user một phiên Active: enum lưu int (Active = 0) nên filter số.
        b.HasIndex(x => x.UserId).IsUnique().HasFilter("status = 0");
        b.HasIndex(x => new { x.UserId, x.StartedAtServer });
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.WorkItem).WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Restrict);
    }
}
