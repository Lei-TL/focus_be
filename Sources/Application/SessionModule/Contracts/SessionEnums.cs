using Domain.Enums;
namespace Application.SessionModule.Contracts;

// Tra cứu enum cho HTTP validation/response để endpoint không using Domain.
public static class SessionEnums
{
    public static string EventTypes => string.Join(", ", Enum.GetNames<EventType>());
    public static string EventSources => string.Join(", ", Enum.GetNames<EventSource>());

    public static bool IsEventType(string? value) =>
        value is not null && Enum.GetNames<EventType>().Contains(value, StringComparer.Ordinal);

    public static bool IsEventSource(string? value) =>
        value is not null && Enum.GetNames<EventSource>().Contains(value, StringComparer.Ordinal);

    public static string EndReasons => string.Join(", ",
        [nameof(SessionStatus.Completed), nameof(SessionStatus.Cancelled)]);

    public static bool IsEndReason(string? value) =>
        value == nameof(SessionStatus.Completed) || value == nameof(SessionStatus.Cancelled);

    public static SessionStatus ParseEndStatus(string reason) =>
        reason == nameof(SessionStatus.Completed) ? SessionStatus.Completed : SessionStatus.Cancelled;
}
