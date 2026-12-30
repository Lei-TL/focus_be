using System.Text.Json;
using Application.MonthlyTreeModule.Contracts;
using Application.SessionModule.Contracts;
using Application.UserModule.Contracts;
using Application.WorkItemModule.Contracts;
using Domain.Enums;

namespace WebApis.OpenApi;

// Thông tin hợp đồng mà NSwag không suy ra được từ reflection: trường nhận tên
// enum Domain (DTO lưu string nên phải gắn giá trị tại đây, lấy tự động qua
// Enum.GetNames), giới hạn validator mà FluentValidation processor không đọc
// (rule trong ChildRules/DependentRules, rule ẩn), và danh sách DTO response cần
// đánh required. Giá trị enum không gõ tay.
public static class OpenApiContract
{
    // (tên schema, tên property camelCase) -> enum Domain mà field chỉ nhận tên.
    public static readonly IReadOnlyDictionary<(string Schema, string Property), Type> EnumFields =
        new Dictionary<(string, string), Type>
        {
            [("CreateWorkItemRequest", "type")] = typeof(TaskType),
            [("CreateWorkItemRequest", "complexity")] = typeof(Complexity),
            [("UpdateWorkItemRequest", "type")] = typeof(TaskType),
            [("UpdateWorkItemRequest", "complexity")] = typeof(Complexity),
            [("ChangeStatusRequest", "status")] = typeof(WorkItemStatus),
            [("SessionEventInput", "type")] = typeof(EventType),
            [("SessionEventInput", "source")] = typeof(EventSource),
            [("WorkItemDetail", "type")] = typeof(TaskType),
            [("WorkItemDetail", "complexity")] = typeof(Complexity),
            [("WorkItemDetail", "status")] = typeof(WorkItemStatus),
            [("WorkItemDetailWithLinks", "type")] = typeof(TaskType),
            [("WorkItemDetailWithLinks", "complexity")] = typeof(Complexity),
            [("WorkItemDetailWithLinks", "status")] = typeof(WorkItemStatus),
            [("SessionDetail", "status")] = typeof(SessionStatus),
            [("SessionRead", "status")] = typeof(SessionStatus),
            [("SessionRead", "scoringStatus")] = typeof(ScoringStatus),
            [("SessionRead", "taskTypeAtScoring")] = typeof(TaskType),
            [("SessionHistoryItem", "taskTypeAtScoring")] = typeof(TaskType),
            [("WeeklyTaskType", "taskType")] = typeof(TaskType),
            [("EndedSessionDetail", "taskTypeAtScoring")] = typeof(TaskType),
            [("TreeSession", "taskType")] = typeof(TaskType),
            [("CurrentSession", "status")] = typeof(SessionStatus),
            [("EndedSessionDetail", "status")] = typeof(SessionStatus),
            [("EndedSessionDetail", "scoringStatus")] = typeof(ScoringStatus),
            [("UserProfile", "role")] = typeof(UserRole),
        };

    // reason của End chỉ nhận tập cố định {Completed, Cancelled}, suy từ tên enum.
    public static string[] EndReasonValues() =>
        [nameof(SessionStatus.Completed), nameof(SessionStatus.Cancelled)];

    // Thuộc tính request mà validator bắt buộc nhưng schema processor hiện tại bỏ sót
    // (rule nằm trong ChildRules/DependentRules hoặc field value-type không có rule).
    // Khoá là tên type request, giá trị là tên property C#.
    public static readonly IReadOnlyDictionary<string, string[]> RequestRequiredOverrides =
        new Dictionary<string, string[]>
        {
            ["ImportIssueRequest"] = ["Url"],
            ["StartSessionRequest"] = ["WorkItemId"],
            ["SaveSessionNotesRequest"] = ["Version"],
            ["SessionEventInput"] = ["ClientEventId", "Type", "Source", "ClientTs"],
        };

    // Số phần tử mảng theo validator.
    public static readonly IReadOnlyDictionary<(string Schema, string Property), (int Min, int Max)> ArrayBounds =
        new Dictionary<(string, string), (int, int)>
        {
            [("RecordSessionEventsRequest", "events")] = (1, 200),
            [("WeeklyStats", "days")] = (7, 7),
        };

    // Độ dài chuỗi đơn giản theo validator (title dùng rule trim nên NSwag không đọc).
    public static readonly IReadOnlyDictionary<(string Schema, string Property), (int Min, int Max)> StringBounds =
        new Dictionary<(string, string), (int, int)>
        {
            [("CreateWorkItemRequest", "title")] = (1, 200),
            [("UpdateWorkItemRequest", "title")] = (1, 200),
            [("WorkItemDevContextInput", "projectName")] = (0, 120),
            [("WorkItemDevContextInput", "issueKey")] = (0, 64),
            [("WorkItemDevContextInput", "branchName")] = (0, 255),
            [("WorkItemDevContextInput", "filePath")] = (0, 512),
            [("WorkItemDevContextInput", "nextAction")] = (0, 500),
            [("SaveSessionNotesRequest", "quickNote")] = (0, 2000),
            [("SaveSessionNotesRequest", "done")] = (0, 2000),
            [("SaveSessionNotesRequest", "nextAction")] = (0, 500),
        };

    // DTO response (Application) để test đối chiếu required và schema name.
    public static readonly Type[] ResponseDtoTypes =
    [
        typeof(UserProfile),
        typeof(TokenPair),
        typeof(WorkItemDetail),
        typeof(WorkItemDevContext),
        typeof(WorkItemDetailWithLinks),
        typeof(PagedResult<WorkItemDetail>),
        typeof(DependencyDetail),
        typeof(SessionDetail),
        typeof(SessionRead),
        typeof(SessionNotes),
        typeof(SessionHistoryItem),
        typeof(SessionHistoryPage),
        typeof(WeeklyStats),
        typeof(WeeklyDay),
        typeof(WeeklyTaskType),
        typeof(WeeklyProject),
        typeof(CurrentSession),
        typeof(EndedSessionDetail),
        typeof(TreeSession),
        typeof(RecordedEvents),
    ];

    public static string JsonName(string propertyName) => JsonNamingPolicy.CamelCase.ConvertName(propertyName);

    public static bool IsRequestType(Type type) =>
        type == typeof(WorkItemDevContextInput) ||
        type.Namespace is { } ns && ns.StartsWith("WebApis.Endpoints", StringComparison.Ordinal);

    public static bool IsAuthoredType(Type type) =>
        type.Namespace is { } ns &&
        (ns.StartsWith("Application.", StringComparison.Ordinal) || ns.StartsWith("WebApis.", StringComparison.Ordinal));

    // Tái tạo cách NSwag đặt tên schema (PagedResult<WorkItemDetail> -> PagedResultOfWorkItemDetail).
    public static string SchemaNameFor(Type type)
    {
        if (!type.IsGenericType)
            return type.Name;
        var name = type.Name.Split('`')[0];
        var arguments = type.GetGenericArguments().Select(SchemaNameFor);
        return name + "Of" + string.Join("And", arguments);
    }
}
