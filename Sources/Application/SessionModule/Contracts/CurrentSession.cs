using Domain.Enums;
namespace Application.SessionModule.Contracts;

// Q1/Q3: GET /sessions/current trả snapshot phiên Active đã persisted. serverNow do
// tầng service lấy SAU truy vấn (không phải commit timestamp), không bảo đảm snapshot
// không đổi ngay sau GET. Contract riêng, không đụng DTO SessionDetail của Start.
public sealed record CurrentSession(Guid SessionId, Guid WorkItemId, string Status,
    DateTimeOffset ServerStartTime, int PlannedSeconds, DateTimeOffset ServerNow);

// Projection store trả về: dữ liệu persisted chưa kèm serverNow.
public sealed record ActiveSessionSnapshot(Guid SessionId, Guid WorkItemId,
    DateTimeOffset ServerStartTime, int PlannedSeconds, SessionStatus Status);
