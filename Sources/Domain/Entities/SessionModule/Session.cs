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
    public int EffectiveSeconds { get; set; }
    public double QualityScore { get; set; }
    public double GrowthDelta { get; set; }
    public int? CreditedSeconds { get; set; }
    public DateOnly? ScoringLocalDate { get; set; }
    public ScoringStatus ScoringStatus { get; set; } = ScoringStatus.NotScored;
    public ScoringFlags ScoringFlags { get; set; }
    // Nullable evidence preserves uncertainty for sessions closed before tree capture.
    public bool? TreeIsValid { get; set; }
    public TaskType? TreeTaskType { get; set; }
    public bool? TreeBranchAttached { get; set; }
    // Unknown for historical sessions that predate title capture.
    public string? TreeWorkItemTitle { get; set; }
    public string? TreeProjectName { get; set; }
    // Null for sessions scored before the cap decision was recorded.
    public bool? DailyCapApplied { get; set; }
    public string? QuickNote { get; set; }
    public string? Done { get; set; }
    public string? NextAction { get; set; }
    public int NotesVersion { get; set; }
    // Cặp phiên bản đã gửi ở lần lưu bước tiếp theo gần nhất, không thay đổi khi chỉ ghi nhanh.
    public int? HandoffSourceVersion { get; set; }
    public int? HandoffSourceContextVersion { get; set; }
    public SessionStatus Status { get; set; } = SessionStatus.Active;
    public User User { get; set; } = null!;
    public WorkItem WorkItem { get; set; } = null!;
    public ICollection<ActivityEvent> Events { get; set; } = new List<ActivityEvent>();
}
