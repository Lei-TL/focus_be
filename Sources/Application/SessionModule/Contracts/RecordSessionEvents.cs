using Domain.Enums;
namespace Application.SessionModule.Contracts;

public sealed record SessionEventData(EventType Type, EventSource Source,
    DateTimeOffset ClientTs, Guid ClientEventId)
{
    // Boundary duy nhất chuẩn hoá clientTs về UTC: client được gửi offset theo giờ địa phương
    // (TASKS/M3_02_EVENTS.md "timestamp có timezone"), trong khi Npgsql chỉ nhận offset 0 cho
    // timestamptz. Instant giữ nguyên, chỉ khác cách biểu diễn.
    public static SessionEventData FromRaw(string type, string source,
        DateTimeOffset clientTs, Guid clientEventId) => new(
        Enum.Parse<EventType>(type), Enum.Parse<EventSource>(source),
        clientTs.ToUniversalTime(), clientEventId);
}

public enum RecordEventsOutcome { Recorded, SessionNotFound, SessionClosed }

public sealed record RecordedEvents(int ReceivedCount, int InsertedCount, int DuplicateCount);
