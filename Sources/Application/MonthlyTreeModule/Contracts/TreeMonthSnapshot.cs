namespace Application.MonthlyTreeModule.Contracts;

// Seed and revision are decimal strings to preserve the full Int64 range in JavaScript.
public sealed record TreeMonthSnapshot(string Month, string AsOfDate, string Seed, int RulesVersion,
    string Revision, bool Partial, int UnknownMonthCount, double? TotalCredit, bool CreditOverflow,
    int? Streak, bool StreakIncomplete, IReadOnlyList<TreeWorkItem> Items,
    bool Materialized, string? NextCursor, int TotalSessions, int ValidCount, int CancelledCount,
    int PendingCount, int BranchCount, IReadOnlyList<TreeTypeCredit> CreditedByType,
    string SnapshotToken, IReadOnlyList<TreeCluster> Clusters);

// Decimal strings preserve the aggregate exactly across JavaScript clients.
public sealed record TreeTypeCredit(string TaskType, string CreditedSeconds);

// A bucket can contain multiple work items; it is not a semantic tree branch.
public sealed record TreeCluster(string Id, string Status, string Placement, long Count);

public sealed record TreeWorkItem(Guid Id, string? Title, IReadOnlyList<TreeSession> Sessions);

public sealed record TreeSession(Guid Id, string LocalDate, string Status, string Placement,
    double? QualityScore, int GrossSeconds, int EffectiveSeconds, int? CreditedSeconds, double? GrowthDelta,
    string? TaskType, string[] Flags, string? WorkItemTitleAtScoring)
{
    public required DateTimeOffset ServerStartTime { get; init; }
    public string? ProjectNameAtScoring { get; init; }
    public bool? DailyCapApplied { get; init; }
}
