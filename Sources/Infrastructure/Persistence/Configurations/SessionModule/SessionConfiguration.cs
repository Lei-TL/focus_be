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
        b.ToTable(t => t.HasCheckConstraint("ck_sessions_scoring",
            "effective_seconds >= 0 AND quality_score >= 0 AND quality_score <= 1 AND growth_delta >= 0 AND (credited_seconds IS NULL OR credited_seconds >= 0) AND scoring_status IN (0, 1) AND scoring_flags >= 0 AND scoring_flags <= 31"));
        b.Property(x => x.EffectiveSeconds).HasDefaultValue(0);
        b.Property(x => x.QualityScore).HasDefaultValue(0d);
        b.Property(x => x.GrowthDelta).HasDefaultValue(0d);
        b.Property(x => x.ScoringStatus).HasDefaultValue(Domain.Enums.ScoringStatus.NotScored);
        b.Property(x => x.ScoringFlags).HasDefaultValue(Domain.Enums.ScoringFlags.None);
        b.Property(x => x.TreeWorkItemTitle).HasMaxLength(200);
        b.Property(x => x.TreeProjectName).HasMaxLength(120);
        b.Property(x => x.QuickNote).HasMaxLength(2000);
        b.Property(x => x.Done).HasMaxLength(2000);
        b.Property(x => x.NextAction).HasMaxLength(500);
        b.Property(x => x.NotesVersion).HasDefaultValue(0);
        b.HasIndex(x => new { x.UserId, x.ScoringLocalDate });
        // Mỗi user một phiên Active: enum lưu int (Active = 0) nên filter số.
        b.HasIndex(x => x.UserId).IsUnique().HasFilter("status = 0");
        b.HasIndex(x => new { x.UserId, x.StartedAtServer });
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.WorkItem).WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Restrict);
    }
}
