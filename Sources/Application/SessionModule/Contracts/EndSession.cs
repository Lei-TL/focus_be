using Domain.Enums;
namespace Application.SessionModule.Contracts;

public enum EndSessionOutcome { Ended, AlreadyClosed, SessionNotFound }

public sealed record EndedSessionDetail(Guid SessionId, Guid WorkItemId, string Status,
    DateTimeOffset ServerStartTime, DateTimeOffset ServerEndTime, int PlannedSeconds, int GrossSeconds,
    int EffectiveSeconds, double QualityScore, double GrowthDelta, int? CreditedSeconds,
    string ScoringStatus, string[] ScoringFlags)
{
    public static EndedSessionDetail From(Domain.Entities.SessionModule.Session session) => new(
        session.Id, session.WorkItemId, session.Status.ToString(), session.StartedAtServer,
        session.EndedAtServer!.Value, session.PlannedSeconds, session.GrossSeconds,
        session.EffectiveSeconds, session.QualityScore, session.GrowthDelta, session.CreditedSeconds,
        session.ScoringStatus.ToString(), ScoreFlagNames.From(session.ScoringFlags));
}

public static class ScoreFlagNames
{
    public static string[] From(ScoringFlags flags) => Enum.GetValues<ScoringFlags>()
        .Where(f => f != ScoringFlags.None && flags.HasFlag(f)).Select(f => f.ToString()).ToArray();
}
