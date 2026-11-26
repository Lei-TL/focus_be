namespace Infrastructure.SessionModule.Persistence;

// Shared across scoped stores within one host, so a failed first page does not
// prevent later scans from reaching other users.
public sealed class SessionTimeoutCursor
{
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal DateTimeOffset? LastStart { get; set; }
    internal Guid LastId { get; set; }
}
