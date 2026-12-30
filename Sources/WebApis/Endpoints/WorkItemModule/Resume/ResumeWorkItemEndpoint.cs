using Application.Authentication;
using Application.WorkItemModule.Contracts;
using Application.WorkItemModule.Services;
using FastEndpoints;

namespace WebApis.Endpoints.WorkItemModule.Resume;

public sealed class ResumeWorkItemEndpoint(WorkItemApplicationService service, ICurrentUser current)
    : EndpointWithoutRequest<IResult>
{
    public override void Configure()
    {
        Get("/work-items/resume");
        Summary(s => s.Summary = "Find the open work item of the most recently completed focus session");
        Description(b =>
        {
            b.Produces<ResumeWorkItem>(200);
            b.Produces(401);
        });
    }

    public override async Task<IResult> ExecuteAsync(CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        HttpContext.Response.Headers.CacheControl = "no-store";
        return Results.Ok(await service.ResumeAsync(ownerId, ct));
    }
}
