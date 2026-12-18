using Application.Authentication;
using Application.WorkItemModule.Abstractions;
using Application.WorkItemModule.Contracts;
using FastEndpoints;
namespace WebApis.Endpoints.WorkItemModule.GitHub;

public sealed class PreviewIssueRequest
{
    [QueryParam] public string? Url { get; init; }
}

public sealed class PreviewIssueEndpoint(IGitHubIssueReader reader, ICurrentUser current)
    : Endpoint<PreviewIssueRequest, IResult>
{
    public override void Configure()
    {
        Get("/work-items/github/preview");
        Summary(s => s.Summary = "Preview a public GitHub issue without creating work or starting a session");
        Description(b => { b.Produces<GitHubIssuePreview>(200); IssueLookupProblem.Describe(b); });
    }

    public override async Task<IResult> ExecuteAsync(PreviewIssueRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid) return Results.Unauthorized();
        try { return Results.Ok(await reader.ReadAsync(request.Url, ct)); }
        catch (IssueLookupException ex) { return IssueLookupProblem.From(ex.Error); }
    }
}
