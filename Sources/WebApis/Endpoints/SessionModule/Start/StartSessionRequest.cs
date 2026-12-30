namespace WebApis.Endpoints.SessionModule.Start;

public sealed class StartSessionRequest
{
    public Guid WorkItemId { get; set; }
    public int? PlannedSeconds { get; set; }
}
