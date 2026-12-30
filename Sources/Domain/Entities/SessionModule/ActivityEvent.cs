using Domain.Enums;
namespace Domain.Entities.SessionModule;
public sealed class ActivityEvent : BaseEntity
{
    public Guid SessionId { get; set; }
    public EventType Type { get; set; }
    public EventSource Source { get; set; }
    public DateTimeOffset ServerTs { get; set; }
    public DateTimeOffset ClientTs { get; set; }
    public Guid ClientEventId { get; set; }
    public bool IsSuspicious { get; set; }
    public Session Session { get; set; } = null!;
}
