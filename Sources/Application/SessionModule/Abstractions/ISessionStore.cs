using Application.SessionModule.Contracts;
using Domain.Entities.SessionModule;
using Domain.Enums;
namespace Application.SessionModule.Abstractions;

public interface ISessionStore
{
    Task<int?> GetDefaultSessionMinutesAsync(Guid ownerId, CancellationToken ct);
    // Q1/Q3: đọc phiên Active của owner, kể cả đã quá hạn nhưng worker chưa xử lý.
    // Chỉ đọc persisted (projection, AsNoTracking), KHÔNG auto-end/quét timeout/ghi.
    // Null khi owner không có phiên Active.
    Task<ActiveSessionSnapshot?> GetActiveSessionAsync(Guid ownerId, CancellationToken ct);
    // Q2/Q3/Q4: đọc một phiên bất kỳ (Active/Completed/Cancelled) thuộc owner, projection
    // AsNoTracking một snapshot. Scope owner ngay trong query: missing/foreign/Guid.Empty
    // đều null -> 404, không tiết lộ sessionId người khác. Không FOR UPDATE, không tải
    // Events/User, không ghi và không auto-end/chạy timeout trong GET.
    Task<SessionReadSnapshot?> GetSessionAsync(Guid ownerId, Guid sessionId, CancellationToken ct);
    Task<(SaveSessionNotesOutcome Outcome, SessionNotes? Notes)> TrySaveNotesAsync(
        Guid ownerId, Guid sessionId, SaveSessionNotes command, CancellationToken ct);
    // Lấy giờ sau khi khóa chủ và đủ điều kiện mở để không tính thời gian chờ End của phiên trước.
    Task<(StartSessionOutcome Outcome, Session? Session, Guid ActiveSessionId)> TryStartAsync(
        Guid ownerId, Guid workItemId, int plannedSeconds, TimeProvider clock, CancellationToken ct);
    // Chốt một lần: khóa row session, đóng rồi thì trả bản đã lưu (không đổi reason/timestamp).
    // F02: giờ chốt đọc sau khi có khóa và xác nhận Active, để timestamp kết quả
    // luôn phù hợp thứ tự mutation (không có event được nhận nào mới hơn EndedAtServer).
    Task<(EndSessionOutcome Outcome, Session? Session)> TryEndSessionAsync(Guid ownerId,
        Guid sessionId, SessionStatus status, TimeProvider clock, CancellationToken ct);
    // Ghi cả lô nguyên tử: khóa row session, từ chối khi đã đóng, ON CONFLICT
    // bỏ qua trùng (giữ payload/server time lần đầu). ServerTs/suspicious tính sẵn.
    Task<(RecordEventsOutcome Outcome, int InsertedCount)> TryRecordEventsAsync(Guid ownerId,
        Guid sessionId, IReadOnlyList<(SessionEventData Event, DateTimeOffset ServerTs, bool IsSuspicious)> batch,
        CancellationToken ct);
    // D4/D5: đóng hàng loạt phiên Active còn sót lại quá mốc chính sách, tối đa batchSize mỗi lượt.
    // Chỉ chạm phiên còn Active, khóa row SKIP LOCKED để nhiều worker/process không ghi đè.
    Task<int> CloseExpiredActiveSessionsAsync(DateTimeOffset now, int batchSize, CancellationToken ct);

    Task<SessionHistorySlice> ListSessionsAsync(Guid ownerId, SessionHistoryFilter filter,
        SessionHistoryPosition? after, CancellationToken ct);

    Task<WeeklyStatsSnapshot> GetWeeklyStatsAsync(Guid ownerId, DateOnly first, DateOnly last, CancellationToken ct);
}
