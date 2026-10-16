using Domain.Entities.UserModule;
using Domain.Entities.WorkItemModule;
using Domain.Enums;
namespace Domain.Entities.SessionModule;
public sealed class Session : BaseEntity
{
    public Guid UserId { get; set; }
    public Guid WorkItemId { get; set; }
    public DateTimeOffset StartedAtServer { get; set; }
    public DateTimeOffset? EndedAtServer { get; set; }
    public int PlannedSeconds { get; set; }
    public int GrossSeconds { get; set; }
    public SessionStatus Status { get; set; } = SessionStatus.Active;
    public User User { get; set; } = null!;
    public WorkItem WorkItem { get; set; } = null!;
    public ICollection<ActivityEvent> Events { get; set; } = new List<ActivityEvent>();
}
