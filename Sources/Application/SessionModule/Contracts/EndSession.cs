using Domain.Enums;
namespace Application.SessionModule.Contracts;

public enum EndSessionOutcome { Ended, AlreadyClosed, SessionNotFound }

public sealed record EndedSessionDetail(Guid SessionId, Guid WorkItemId, string Status,
    DateTimeOffset ServerStartTime, DateTimeOffset ServerEndTime, int PlannedSeconds, int GrossSeconds)
{
    public static EndedSessionDetail From(Domain.Entities.SessionModule.Session session) => new(
        session.Id, session.WorkItemId, session.Status.ToString(), session.StartedAtServer,
        session.EndedAtServer!.Value, session.PlannedSeconds, session.GrossSeconds);
}
