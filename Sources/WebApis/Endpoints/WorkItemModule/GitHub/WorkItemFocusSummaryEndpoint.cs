using Application.Authentication;
using Application.WorkItemModule.Abstractions;
using Application.WorkItemModule.Contracts;
using FastEndpoints;
namespace WebApis.Endpoints.WorkItemModule.GitHub;

public sealed class WorkItemFocusSummaryRequest
{
    public Guid Id { get; init; }
}

public sealed class WorkItemFocusSummaryEndpoint(ILinkedWorkItemStore store, ICurrentUser current)
    : Endpoint<WorkItemFocusSummaryRequest, IResult>
{
    public override void Configure()
    {
        Get("/work-items/{id}/focus-summary");
        Summary(s => s.Summary = "Count closed sessions and sum known credited seconds for the owner's work item");
        Description(b => { b.Produces<WorkItemFocusSummary>(200); b.Produces(401); b.Produces(404); });
    }

    public override async Task<IResult> ExecuteAsync(WorkItemFocusSummaryRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid owner) return Results.Unauthorized();
        var result = await store.GetSummaryAsync(owner, request.Id, ct);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }
}
