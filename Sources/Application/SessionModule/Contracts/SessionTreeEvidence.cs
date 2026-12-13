using Domain.Enums;
namespace Application.SessionModule.Contracts;

// Cùng dữ kiện đã lưu cho end, detail và từng lá. Chỉ vị trí có thể thay đổi khi đóng việc.
public readonly record struct SessionTreeEvidence(DateOnly? LocalDate, bool? IsValid, bool? BranchAttached,
    TaskType? Type, string? WorkItemTitle, string? ProjectName, bool? CapApplied)
{
    public string Status(SessionStatus status) => status switch
    {
        SessionStatus.Cancelled => "cancelled",
        SessionStatus.Completed when IsValid == true => "valid",
        SessionStatus.Completed when IsValid == false => "invalid",
        _ => "unknown"
    };

    public string Placement => BranchAttached switch
    {
        true => "branch",
        false => "pending",
        null => "unknown"
    };

    // Không suy ra việc chạm trần từ số giây hoặc cấu hình hiện tại.
    public bool? DailyCapApplied(ScoringStatus scoringStatus, int? creditedSeconds) =>
        scoringStatus == ScoringStatus.Scored && LocalDate.HasValue && IsValid.HasValue && creditedSeconds.HasValue
            ? CapApplied : null;
}
