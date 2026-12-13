using Domain.Enums;
namespace Application.SessionModule.Contracts;

// Q2: GET /sessions/{id} trả snapshot persisted của một phiên thuộc owner. serverEndTime
// và grossSeconds nullable để Active (chưa chốt) khác phiên đóng thật bằng 0 giây; DB vẫn
// non-null default 0, đây chỉ là projection DTO, không đổi entity/migration. DTO đọc riêng,
// không mở rộng SessionDetail của Start hay sửa response End ngầm.
public sealed record SessionRead(Guid SessionId, Guid WorkItemId, string Status,
    DateTimeOffset ServerStartTime, DateTimeOffset? ServerEndTime, int PlannedSeconds,
    int? GrossSeconds, int? EffectiveSeconds, double? QualityScore, double? GrowthDelta,
    int? CreditedSeconds, string ScoringStatus, string[] ScoringFlags, DateOnly? ScoringLocalDate, string TreeStatus, string Placement,
    string? TaskTypeAtScoring, string? WorkItemTitleAtScoring, string? ProjectNameAtScoring, bool? DailyCapApplied,
    SessionNotes Notes);

// Projection store trả về: dữ liệu persisted thô, chưa quyết nullability theo trạng thái.
public sealed record SessionReadSnapshot(Guid SessionId, Guid WorkItemId, SessionStatus Status,
    DateTimeOffset ServerStartTime, DateTimeOffset? ServerEndTime, int PlannedSeconds,
    int GrossSeconds, SessionNotes Notes, int EffectiveSeconds = 0, double QualityScore = 0, double GrowthDelta = 0,
    int? CreditedSeconds = null, ScoringStatus ScoringStatus = ScoringStatus.NotScored,
    ScoringFlags ScoringFlags = ScoringFlags.None, SessionTreeEvidence Tree = default);
