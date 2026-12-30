using Application.Authentication;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Mvc;
namespace WebApis.Endpoints.SessionModule.End;

public sealed class EndSessionEndpoint(SessionApplicationService service, ICurrentUser current)
    : Endpoint<EndSessionRequest, IResult>
{
    public override void Configure()
    {
        Post("/sessions/{id}/end");
        Summary(s => { s.Summary = "End a focus session"; });
        Description(b =>
        {
            b.Produces<EndedSessionDetail>(200);
            b.Produces<HttpValidationProblemDetails>(400);
            b.Produces(401);
            b.Produces(404);
        });
    }

    public override async Task<IResult> ExecuteAsync(EndSessionRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        // Validator đã chứng minh reason nên parse an toàn.
        // D3: gọi lại khi đã đóng trả 200 bản đã lưu, cùng shape với chốt mới.
        var (outcome, detail) = await service.EndSessionAsync(
            ownerId, request.Id, SessionEnums.ParseEndStatus(request.Reason!), ct);
        return outcome == EndSessionOutcome.SessionNotFound ? Results.NotFound() : Results.Ok(detail);
    }
}
