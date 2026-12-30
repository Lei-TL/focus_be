using System.Globalization;
using Domain.Enums;

namespace Application.SessionModule.Contracts;

public sealed record SessionHistoryItem(Guid SessionId, Guid WorkItemId, string Status,
    DateTimeOffset ServerStartTime, DateTimeOffset ServerEndTime, int PlannedSeconds, int GrossSeconds,
    int EffectiveSeconds, int? CreditedSeconds, DateOnly? ScoringLocalDate, string? TaskTypeAtScoring,
    string? WorkItemTitleAtScoring, string? ProjectNameAtScoring, SessionNotes Notes);

public sealed record SessionHistoryPage(IReadOnlyList<SessionHistoryItem> Items, string? NextCursor, int UnknownDateCount);

public sealed record SessionHistoryPosition(DateTimeOffset EndedAt, Guid SessionId);

public sealed record SessionHistorySlice(IReadOnlyList<SessionHistoryItem> Items, SessionHistoryPosition? Next, int UnknownDateCount);

public sealed record SessionHistoryFilter(DateOnly? From, DateOnly? To, Guid? WorkItemId, SessionStatus? Status, int PageSize)
{
    public static SessionHistoryFilter? FromRaw(string? from, string? to, Guid? workItemId, string? status, int pageSize)
    {
        if (pageSize is < 1 or > 100 || status is not (null or "Completed" or "Cancelled"))
            return null;
        if (!TryDate(from, out var first) || !TryDate(to, out var last) || first > last)
            return null;
        return new SessionHistoryFilter(first, last, workItemId,
            status is null ? null : Enum.Parse<SessionStatus>(status), pageSize);
    }

    private static bool TryDate(string? value, out DateOnly? result)
    {
        result = null;
        if (value is null) return true;
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return false;
        result = day;
        return true;
    }
}
