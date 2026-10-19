namespace Infrastructure.SessionModule.BackgroundServices;

// D5: lịch quét cấu hình bằng giây (mặc định 60). Enabled cho phép tắt worker trong
// host test/export để không chạm DB ngoài phạm vi cần thiết.
public sealed class SessionTimeoutWorkerOptions
{
    public bool Enabled { get; set; } = true;
    public int ScanIntervalSeconds { get; set; } = Application.SessionModule.Contracts.SessionTimeoutPolicy.ScanIntervalSeconds;
}
