using System.Globalization;

namespace Application.SessionModule.Contracts;

public sealed record WeeklyStats(DateOnly WeekStart, long? CreditedSeconds, IReadOnlyList<WeeklyDay> Days,
    IReadOnlyList<WeeklyTaskType> ByTaskType, IReadOnlyList<WeeklyProject> ByProject, bool Partial, int UnknownDateCount)
{
    public static bool TryWeekStart(string? value, out DateOnly weekStart) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out weekStart)
        && weekStart.DayOfWeek == DayOfWeek.Monday && weekStart.DayNumber <= DateOnly.MaxValue.DayNumber - 6;
}

public sealed record WeeklyDay(DateOnly Date, long? CreditedSeconds, bool Partial);
public sealed record WeeklyTaskType(string? TaskType, long CreditedSeconds);
public sealed record WeeklyProject(string? ProjectName, long CreditedSeconds);

// Chỉ chứa ngày có phiên. Các ngày trống được bổ sung sau khi xác định tổng.
public sealed record WeeklyStatsSnapshot(IReadOnlyList<WeeklyDay> Days, IReadOnlyList<WeeklyTaskType> ByTaskType,
    IReadOnlyList<WeeklyProject> ByProject, int UnknownDateCount);
