using Application.Authentication;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using FastEndpoints;
namespace WebApis.Endpoints.SessionModule.Start;

public sealed class StartSessionEndpoint(SessionApplicationService service, ICurrentUser current)
    : Endpoint<StartSessionRequest, IResult>
{
    public override void Configure() => Post("/sessions/start");

    public override async Task<IResult> ExecuteAsync(StartSessionRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        var (outcome, detail, activeId) = await service.StartAsync(
            ownerId, request.WorkItemId, request.PlannedSeconds, ct);
        return outcome switch {
            StartSessionOutcome.Started => Results.Created(
                $"/sessions/{detail!.SessionId}", detail),
            StartSessionOutcome.WorkItemNotFound => Results.NotFound(),
            StartSessionOutcome.WorkItemNotOpen => Results.Conflict(
                new { error = "Work item is not open." }),
            _ => Results.Conflict(new { error = "An active session already exists.", sessionId = activeId })
        };
    }
}
