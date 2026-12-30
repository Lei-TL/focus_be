using Application.Authentication;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using FastEndpoints;
namespace WebApis.Endpoints.SessionModule.Current;

public sealed class CurrentSessionEndpoint(SessionApplicationService service, ICurrentUser current)
    : EndpointWithoutRequest<IResult>
{
    public override void Configure()
    {
        Get("/sessions/current");
        Summary(s => { s.Summary = "Get the owner's active focus session"; });
        Description(b =>
        {
            b.Produces<CurrentSession>(200);
            b.Produces(204);
            b.Produces(401);
        });
    }

    public override async Task<IResult> ExecuteAsync(CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        var session = await service.GetCurrentAsync(ownerId, ct);
        // Q1: 200/204 không cache; không ETag/304/Redis. Chỉ gắn cho nhánh không-401.
        HttpContext.Response.Headers.CacheControl = "no-store";
        return session is null ? Results.NoContent() : Results.Ok(session);
    }
}
