using Domain.Enums;
namespace Application.SessionModule.Contracts;

public enum EndSessionOutcome { Ended, AlreadyClosed, SessionNotFound }

public sealed record EndedSessionDetail(Guid SessionId, Guid WorkItemId, string Status,
    DateTimeOffset ServerStartTime, DateTimeOffset ServerEndTime, int PlannedSeconds, int GrossSeconds,
    int EffectiveSeconds, double QualityScore, double GrowthDelta, int? CreditedSeconds,
    string ScoringStatus, string[] ScoringFlags, DateOnly? ScoringLocalDate, string TreeStatus, string Placement,
    string? TaskTypeAtScoring, string? WorkItemTitleAtScoring, string? ProjectNameAtScoring, bool? DailyCapApplied)
{
    public static EndedSessionDetail From(Domain.Entities.SessionModule.Session session)
    {
        var tree = new SessionTreeEvidence(session.ScoringLocalDate, session.TreeIsValid, session.TreeBranchAttached,
            session.TreeTaskType, session.TreeWorkItemTitle, session.TreeProjectName, session.DailyCapApplied);
        return new EndedSessionDetail(session.Id, session.WorkItemId, session.Status.ToString(), session.StartedAtServer,
            session.EndedAtServer!.Value, session.PlannedSeconds, session.GrossSeconds,
            session.EffectiveSeconds, session.QualityScore, session.GrowthDelta, session.CreditedSeconds,
            session.ScoringStatus.ToString(), ScoreFlagNames.From(session.ScoringFlags),
            tree.LocalDate, tree.Status(session.Status), tree.Placement, tree.Type?.ToString(),
            tree.WorkItemTitle, tree.ProjectName, tree.DailyCapApplied(session.ScoringStatus, session.CreditedSeconds));
    }
}

public static class ScoreFlagNames
{
    public static string[] From(ScoringFlags flags) => Enum.GetValues<ScoringFlags>()
        .Where(f => f != ScoringFlags.None && flags.HasFlag(f)).Select(f => f.ToString()).ToArray();
}
