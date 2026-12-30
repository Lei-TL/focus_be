namespace WebApis.Endpoints.SessionModule.List;

public sealed class ListSessionsRequest
{
    public string? From { get; set; }
    public string? To { get; set; }
    public Guid? WorkItemId { get; set; }
    public string? Status { get; set; }
    public string? Cursor { get; set; }
    public int PageSize { get; set; } = 20;
}
