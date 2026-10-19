using Application.Authentication;
using Application.WorkItemModule.Contracts;
using Application.WorkItemModule.Services;
using FastEndpoints;
namespace WebApis.Endpoints.WorkItemModule.Detail;

public sealed class GetWorkItemEndpoint(WorkItemApplicationService service, ICurrentUser current)
    : Endpoint<GetWorkItemRequest, IResult>
{
    public override void Configure()
    {
        Get("/work-items/{id}");
        Summary(s => { s.Summary = "Get a work item with its dependencies"; });
        Description(b =>
        {
            b.Produces<WorkItemDetailWithLinks>(200);
            b.Produces(401);
            b.Produces(404);
        });
    }

    public override async Task<IResult> ExecuteAsync(GetWorkItemRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        var detail = await service.GetAsync(ownerId, request.Id, ct);
        return detail is null ? Results.NotFound() : Results.Ok(detail);
    }
}
