namespace Domain.Entities.ScoringModule;

public sealed class ConfigEntry : BaseEntity
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string ValueType { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}
