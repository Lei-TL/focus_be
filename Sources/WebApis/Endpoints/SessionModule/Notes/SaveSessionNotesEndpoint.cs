using Application.Authentication;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Mvc;
namespace WebApis.Endpoints.SessionModule.Notes;

public sealed class SaveSessionNotesEndpoint(SessionApplicationService service, ICurrentUser current)
    : Endpoint<SaveSessionNotesRequest, IResult>
{
    public override void Configure()
    {
        Put("/sessions/{id}/notes");
        Summary(s => { s.Summary = "Save a quick note or completed session handoff"; });
        Description(b =>
        {
            b.Produces<SessionNotes>(200);
            b.Produces<HttpValidationProblemDetails>(400);
            b.Produces(401);
            b.Produces(404);
            b.Produces(409);
        });
    }

    public override async Task<IResult> ExecuteAsync(SaveSessionNotesRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        HttpContext.Response.Headers.CacheControl = "no-store";
        var (outcome, notes) = await service.SaveNotesAsync(ownerId, request.Id, request.ToCommand(), ct);
        return outcome switch
        {
            SaveSessionNotesOutcome.Saved => Results.Ok(notes),
            SaveSessionNotesOutcome.Conflict => Results.Conflict(),
            _ => Results.NotFound()
        };
    }
}
