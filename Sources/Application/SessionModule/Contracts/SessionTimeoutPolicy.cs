namespace Application.SessionModule.Contracts;

// D4/D5: mốc đóng theo chính sách và kích thước/lịch quét của worker timeout.
// D4: timeout dùng đúng mốc StartedAtServer + PlannedSeconds + 7200 giây, KHÔNG dùng
// lúc worker tỉnh lại. Mốc có thể tràn DateTimeOffset ở biên cực đại -> clamp.
public static class SessionTimeoutPolicy
{
    public const int GraceSeconds = 7200;
    public const int BatchSize = 100;
    public const int ScanIntervalSeconds = 60;

    public static DateTimeOffset PolicyEnd(DateTimeOffset startedAtServer, int plannedSeconds)
    {
        try
        {
            return startedAtServer.AddSeconds((double)((long)plannedSeconds + GraceSeconds));
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTimeOffset.MaxValue;
        }
    }
}
