using Application.Authentication;
using Application.SessionModule.Contracts;
using Application.SessionModule.Services;
using FastEndpoints;
using Microsoft.AspNetCore.DataProtection;

namespace WebApis.Endpoints.SessionModule.List;

public sealed class ListSessionsEndpoint(SessionApplicationService service, ICurrentUser current,
    IDataProtectionProvider protection) : Endpoint<ListSessionsRequest, IResult>
{
    public override void Configure()
    {
        Get("/sessions");
        Summary(s => s.Summary = "List closed focus sessions in descending order of end time");
        Description(b => { b.Produces<SessionHistoryPage>(200); b.Produces(400); b.Produces(401); });
    }

    public override async Task<IResult> ExecuteAsync(ListSessionsRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid ownerId) return Results.Unauthorized();
        HttpContext.Response.Headers.CacheControl = "no-store";
        var filter = SessionHistoryFilter.FromRaw(request.From, request.To, request.WorkItemId,
            request.Status, request.PageSize);
        if (filter is null) return Results.BadRequest();
        var cursor = new SessionHistoryCursor(protection, ownerId, filter);
        if (!cursor.TryRead(request.Cursor, out var after)) return Results.BadRequest();
        var page = await service.ListSessionsAsync(ownerId, filter, after, ct);
        return Results.Ok(new SessionHistoryPage(page.Items,
            page.Next is null ? null : cursor.Write(page.Next), page.UnknownDateCount));
    }
}
