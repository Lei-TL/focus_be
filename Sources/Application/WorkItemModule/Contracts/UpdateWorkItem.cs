using Domain.Enums;
namespace Application.WorkItemModule.Contracts;

public sealed record UpdateWorkItem(string Title, string? Description, TaskType Type,
    Complexity Complexity, DateTimeOffset? Deadline, int? UserEstimateMinutes,
    WorkItemDevContextInput? DevContext = null, int? ContextVersion = null)
{
    public static UpdateWorkItem FromRaw(string title, string? description, string type,
        string complexity, DateTimeOffset? deadline, int? userEstimateMinutes,
        WorkItemDevContextInput? devContext = null, int? contextVersion = null) => new(title,
        description, Enum.Parse<TaskType>(type), Enum.Parse<Complexity>(complexity),
        deadline, userEstimateMinutes, devContext, contextVersion);
}

public enum UpdateWorkItemOutcome { Updated, NotFound, ContextConflict }
