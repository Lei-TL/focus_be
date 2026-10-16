using Domain.Enums;
namespace Application.SessionModule.Contracts;

public sealed record SessionEventData(EventType Type, EventSource Source,
    DateTimeOffset ClientTs, Guid ClientEventId)
{
    public static SessionEventData FromRaw(string type, string source,
        DateTimeOffset clientTs, Guid clientEventId) => new(
        Enum.Parse<EventType>(type), Enum.Parse<EventSource>(source), clientTs, clientEventId);
}

public enum RecordEventsOutcome { Recorded, SessionNotFound, SessionClosed }

public sealed record RecordedEvents(int ReceivedCount, int InsertedCount, int DuplicateCount);
