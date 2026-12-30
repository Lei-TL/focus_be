namespace Application.SessionModule.Services;

// Thuần túy, unit test trực tiếp: chốt thời điểm kết thúc và tổng giây.
// D4: không nhận end time từ client; clock lùi thì dùng StartedAtServer;
// GrossSeconds = floor elapsed, tối thiểu 0, clamp trước cast Int32.
public static class SessionTiming
{
    public static (DateTimeOffset EndedAt, int GrossSeconds) Finish(
        DateTimeOffset startedAt, DateTimeOffset now)
    {
        var endedAt = now < startedAt ? startedAt : now;
        var gross = (long)Math.Floor((endedAt - startedAt).TotalSeconds);
        if (gross > int.MaxValue) gross = int.MaxValue;
        return (endedAt, (int)gross);
    }
}
