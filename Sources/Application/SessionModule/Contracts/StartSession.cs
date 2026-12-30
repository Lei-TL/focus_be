using Domain.Entities.SessionModule;
namespace Application.SessionModule.Contracts;

public enum StartSessionOutcome { Started, WorkItemNotFound, WorkItemNotOpen, ActiveSessionExists }

public sealed record SessionDetail(Guid SessionId, Guid WorkItemId, DateTimeOffset ServerStartTime,
    int PlannedSeconds, string Status)
{
    public static SessionDetail From(Session session) => new(session.Id, session.WorkItemId,
        session.StartedAtServer, session.PlannedSeconds, session.Status.ToString());
}
