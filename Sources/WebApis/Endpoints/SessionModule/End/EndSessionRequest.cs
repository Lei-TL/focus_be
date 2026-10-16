namespace WebApis.Endpoints.SessionModule.End;

public sealed class EndSessionRequest
{
    public Guid Id { get; set; }
    public string? Reason { get; set; }
}
