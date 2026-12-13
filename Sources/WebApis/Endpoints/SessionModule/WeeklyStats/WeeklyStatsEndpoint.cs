using Application.Authentication;
using Application.SessionModule.Services;
using FastEndpoints;
using Stats = Application.SessionModule.Contracts.WeeklyStats;

namespace WebApis.Endpoints.SessionModule.WeeklyStats;

public sealed class WeeklyStatsRequest
{
    public string WeekStart { get; set; } = "";
}

public sealed class WeeklyStatsEndpoint(SessionApplicationService service, ICurrentUser current)
    : Endpoint<WeeklyStatsRequest, IResult>
{
    public override void Configure()
    {
        Get("/stats/weekly");
        Summary(s => s.Summary = "Read stored credited seconds for a Monday through Sunday week");
        Description(b => { b.Produces<Stats>(200); b.Produces(400); b.Produces(401); });
    }

    public override async Task<IResult> ExecuteAsync(WeeklyStatsRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        HttpContext.Response.Headers.CacheControl = "no-store";
        if (!Stats.TryWeekStart(request.WeekStart, out var monday)) return Results.BadRequest();
        return Results.Ok(await service.GetWeeklyStatsAsync(ownerId, monday, ct));
    }
}
