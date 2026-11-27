namespace Application.MonthlyTreeModule.Contracts;

// Seed and revision are decimal strings to preserve the full Int64 range in JavaScript.
public sealed record TreeMonthSnapshot(string Month, string AsOfDate, string Seed, int RulesVersion,
    string Revision, bool Partial, int UnknownMonthCount, double? TotalCredit, bool CreditOverflow,
    int? Streak, bool StreakIncomplete, IReadOnlyList<TreeWorkItem> Items);

public sealed record TreeWorkItem(Guid Id, string Title, IReadOnlyList<TreeSession> Sessions);

public sealed record TreeSession(Guid Id, string LocalDate, string Status, string Placement,
    double? QualityScore, int GrossSeconds, int EffectiveSeconds, int? CreditedSeconds, double? GrowthDelta,
    string? TaskType, string[] Flags);
