using Application.Authentication;
using Application.WorkItemModule.Contracts;
using Application.WorkItemModule.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Mvc;
namespace WebApis.Endpoints.WorkItemModule.List;

public sealed class ListWorkItemsEndpoint(WorkItemApplicationService service, ICurrentUser current)
    : Endpoint<ListWorkItemsRequest, IResult>
{
    public override void Configure()
    {
        Get("/work-items");
        Summary(s => { s.Summary = "List work items with paging and filters"; });
        Description(b =>
        {
            b.Produces<PagedResult<WorkItemDetail>>(200);
            b.Produces<HttpValidationProblemDetails>(400);
            b.Produces(401);
        });
    }

    public override async Task<IResult> ExecuteAsync(ListWorkItemsRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        var result = await service.ListAsync(WorkItemFilter.FromRaw(request.Status, request.Type,
            request.Page, request.PageSize, request.Q, request.ProjectName), ownerId, ct);
        return Results.Ok(result);
    }
}
