using Application.Authentication;
using Application.WorkItemModule.Contracts;
using Application.WorkItemModule.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Mvc;
namespace WebApis.Endpoints.WorkItemModule.Create;

public sealed class CreateWorkItemEndpoint(WorkItemApplicationService service, ICurrentUser current)
    : Endpoint<CreateWorkItemRequest, IResult>
{
    public override void Configure()
    {
        Post("/work-items");
        Summary(s => { s.Summary = "Create a work item"; });
        Description(b =>
        {
            b.Produces<WorkItemDetail>(201);
            b.Produces<HttpValidationProblemDetails>(400);
            b.Produces(401);
        });
    }

    public override async Task<IResult> ExecuteAsync(CreateWorkItemRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        var detail = await service.CreateAsync(CreateWorkItem.FromRaw(request.Title,
            request.Description, request.Type!, request.Complexity!, request.Deadline,
            request.UserEstimateMinutes, request.DevContext), ownerId, ct);
        return Results.Created($"/work-items/{detail.Id}", detail);
    }
}
