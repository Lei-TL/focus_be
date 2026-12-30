using Domain.Entities.WorkItemModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
namespace Infrastructure.Persistence.Configurations.WorkItemModule;
public sealed class WorkItemConfiguration : IEntityTypeConfiguration<WorkItem>
{
    public void Configure(EntityTypeBuilder<WorkItem> b)
    {
        b.ToTable("work_items", t => t.HasCheckConstraint("ck_work_items_estimate",
            "user_estimate_minutes IS NULL OR user_estimate_minutes > 0"));
        b.ToTable(t => t.HasCheckConstraint("ck_work_items_actual", "actual_seconds >= 0"));
        b.Property(x => x.ActualSeconds).HasDefaultValue(0);
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Description).HasMaxLength(5000);
        b.Property(x => x.GitHubRepository).HasMaxLength(140);
        b.HasIndex(x => new { x.UserId, x.GitHubIssueId }).IsUnique()
            .HasDatabaseName("ux_work_items_owner_github_issue");
        b.Property(x => x.ProjectName).HasMaxLength(120);
        b.Property(x => x.IssueKey).HasMaxLength(64);
        b.Property(x => x.BranchName).HasMaxLength(255);
        b.Property(x => x.FilePath).HasMaxLength(512);
        b.Property(x => x.NextAction).HasMaxLength(500);
        b.Property(x => x.ContextVersion).HasDefaultValue(0);
        b.HasIndex(x => new { x.UserId, x.Status, x.Type, x.Complexity });
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
