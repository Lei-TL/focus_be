using Application.Authentication;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using FastEndpoints;
namespace WebApis.Endpoints.SessionModule.Events;

public sealed class RecordSessionEventsEndpoint(SessionApplicationService service, ICurrentUser current)
    : Endpoint<RecordSessionEventsRequest, IResult>
{
    public override void Configure() => Post("/sessions/{id}/events");

    public override async Task<IResult> ExecuteAsync(RecordSessionEventsRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        // Validator đã chứng minh enums nên Parse an toàn.
        var (outcome, counts) = await service.RecordEventsAsync(ownerId, request.Id,
            request.Events.Select(e => SessionEventData.FromRaw(
                e.Type!, e.Source!, e.ClientTs!.Value, e.ClientEventId)).ToList(), ct);
        return outcome switch {
            RecordEventsOutcome.Recorded => Results.Ok(counts),
            RecordEventsOutcome.SessionNotFound => Results.NotFound(),
            _ => Results.Conflict(new { error = "Session is closed; events are no longer accepted." })
        };
    }
}
