using Domain.Entities;

namespace Domain.Entities.MonthlyTreeModule;

public sealed class MonthlyTree : BaseEntity
{
    public Guid UserId { get; set; }
    public DateOnly Month { get; set; }
    public long Seed { get; set; }
    public int RulesVersion { get; set; } = 1;
    public long Revision { get; set; }
}
