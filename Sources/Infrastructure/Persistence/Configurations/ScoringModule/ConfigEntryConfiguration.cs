using Domain.Entities.ScoringModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Persistence.Configurations.ScoringModule;

public sealed class ConfigEntryConfiguration : IEntityTypeConfiguration<ConfigEntry>
{
    public void Configure(EntityTypeBuilder<ConfigEntry> b)
    {
        b.ToTable("config_entries");
        b.HasIndex(x => x.Key).IsUnique();
        b.Property(x => x.Key).HasMaxLength(128).IsRequired();
        b.Property(x => x.Value).HasMaxLength(128).IsRequired();
        b.Property(x => x.ValueType).HasMaxLength(16).IsRequired();
        b.Property(x => x.Description).HasMaxLength(256).IsRequired();
    }
}
