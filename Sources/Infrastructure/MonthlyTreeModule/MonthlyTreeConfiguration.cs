using Domain.Entities.MonthlyTreeModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.MonthlyTreeModule;

public sealed class MonthlyTreeConfiguration : IEntityTypeConfiguration<MonthlyTree>
{
    public void Configure(EntityTypeBuilder<MonthlyTree> builder)
    {
        builder.ToTable("monthly_trees");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => new { x.UserId, x.Month }).IsUnique();
        builder.HasOne<Domain.Entities.UserModule.User>().WithMany().HasForeignKey(x => x.UserId);
    }
}
