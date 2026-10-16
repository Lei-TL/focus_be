namespace WebApis.Endpoints.SessionModule.Events;

public sealed class RecordSessionEventsRequest
{
    public Guid Id { get; set; }
    public List<SessionEventInput> Events { get; set; } = [];
}

public sealed class SessionEventInput
{
    public Guid ClientEventId { get; set; }
    public string? Type { get; set; }
    public string? Source { get; set; }
    public DateTimeOffset? ClientTs { get; set; }
}
