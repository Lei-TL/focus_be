using Application.SessionModule.Contracts;
using Domain.Enums;
namespace Application.SessionModule.Services;

public static class SessionNotesPolicy
{
    // Trả null khi xung đột. Bản hiện tại được trả nguyên vẹn khi yêu cầu đã được lưu.
    public static SessionNotes? Resolve(SaveSessionNotes command, SessionNotes current,
        SessionStatus status, bool isLatestCompleted, string? workItemNextAction,
        int? handoffSourceVersion = null, int? handoffSourceContextVersion = null)
    {
        if ((command.Done.HasValue || command.NextAction.HasValue) && status != SessionStatus.Completed)
            return null;
        if (command.Version > current.Version) return null;
        if (command.NextAction.HasValue &&
            (command.ContextVersion is null || command.ContextVersion > current.ContextVersion)) return null;

        var desired = current with
        {
            QuickNote = command.QuickNote is { } quick ? quick.Value : current.QuickNote,
            Done = command.Done is { } done ? done.Value : current.Done,
            NextAction = command.NextAction is { } next ? next.Value : current.NextAction
        };
        var changesStep = command.NextAction.HasValue && desired.NextAction != workItemNextAction;
        // Phiên có thể chưa từng lưu bước. Hai phiên bản đã tăng riêng lẻ không chứng minh lần gửi trước thành công.
        var repeatsHandoff = command.Version == handoffSourceVersion &&
            command.ContextVersion == handoffSourceContextVersion;
        if (desired == current && (!changesStep || repeatsHandoff)) return current;
        if (command.Version != current.Version) return null;
        if (command.NextAction.HasValue &&
            (!isLatestCompleted || command.ContextVersion != current.ContextVersion)) return null;

        return desired with
        {
            Version = checked(current.Version + 1),
            ContextVersion = changesStep ? checked(current.ContextVersion + 1) : current.ContextVersion
        };
    }
}
