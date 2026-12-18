using Application.Authentication;
using Application.WorkItemModule.Abstractions;
using Application.WorkItemModule.Contracts;
using FastEndpoints;
namespace WebApis.Endpoints.WorkItemModule.GitHub;

public sealed class ImportIssueRequest
{
    public string? Url { get; init; }
}

public sealed class ImportIssueEndpoint(IGitHubIssueReader reader, ILinkedWorkItemStore store, ICurrentUser current)
    : Endpoint<ImportIssueRequest, IResult>
{
    public override void Configure()
    {
        Post("/work-items/github/import");
        Summary(s => s.Summary = "Get or create the signed-in user's task for a public GitHub issue");
        Description(b => { b.Produces<WorkItemDetail>(200); IssueLookupProblem.Describe(b); });
    }

    public override async Task<IResult> ExecuteAsync(ImportIssueRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid owner) return Results.Unauthorized();
        try
        {
            var issue = await reader.ReadAsync(request.Url, ct);
            return Results.Ok(await store.GetOrImportAsync(owner, issue, ct));
        }
        catch (IssueLookupException ex) { return IssueLookupProblem.From(ex.Error); }
    }
}
