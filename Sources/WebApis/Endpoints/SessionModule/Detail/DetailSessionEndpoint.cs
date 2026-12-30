using Application.Authentication;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Mvc;
namespace WebApis.Endpoints.SessionModule.Detail;

public sealed class DetailSessionEndpoint(SessionApplicationService service, ICurrentUser current)
    : Endpoint<DetailSessionRequest, IResult>
{
    public override void Configure()
    {
        Get("/sessions/{id}");
        Summary(s => { s.Summary = "Read a focus session by id"; });
        Description(b =>
        {
            b.Produces<SessionRead>(200);
            b.Produces<HttpValidationProblemDetails>(400);
            b.Produces(401);
            b.Produces(404);
        });
    }

    public override async Task<IResult> ExecuteAsync(DetailSessionRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        // Q2/Q4: chỉ đọc persisted; missing/foreign/Guid.Empty -> 404 không phân biệt.
        var session = await service.GetSessionAsync(ownerId, request.Id, ct);
        // Q2: 200 không cache; gắn no-store cho mọi nhánh không-401 như Current.
        HttpContext.Response.Headers.CacheControl = "no-store";
        return session is null ? Results.NotFound() : Results.Ok(session);
    }
}
