using Application.SessionModule.Abstractions;
using Application.SessionModule.Contracts;
namespace Application.SessionModule.Services;

// D5: một lượt quét lấy now từ clock (chỉ dùng để so ngưỡng quá hạn), đóng tối đa
// BatchSize phiên. Timestamp kết quả do tầng store chốt theo D4, không phải now.
public sealed class SessionTimeoutService(ISessionStore store, TimeProvider clock) : ISessionTimeoutScanner
{
    public Task<int> ScanOnceAsync(CancellationToken ct) =>
        store.CloseExpiredActiveSessionsAsync(clock.GetUtcNow(), SessionTimeoutPolicy.BatchSize, ct);
}
