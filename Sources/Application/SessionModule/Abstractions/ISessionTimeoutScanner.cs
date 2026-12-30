namespace Application.SessionModule.Abstractions;

// Use case quét đóng phiên quá hạn, tách khỏi vòng lặp hosting để test nhanh
// (clock giả, DB cô lập) mà không cần sleep theo lịch thật.
public interface ISessionTimeoutScanner
{
    Task<int> ScanOnceAsync(CancellationToken ct);
}
