using System.Globalization;
using Application.Authentication;
using Application.MonthlyTreeModule.Abstractions;
using Application.MonthlyTreeModule.Contracts;
using FastEndpoints;

namespace WebApis.Endpoints.MonthlyTreeModule;

public sealed class TreeMonthRequest { public string Month { get; set; } = ""; }

public sealed class TreeMonthEndpoint(IMonthlyTreeReader reader, ICurrentUser current) : Endpoint<TreeMonthRequest, IResult>
{
    public override void Configure()
    {
        Get("/tree/months/{month}");
        Summary(s => s.Summary = "Read the authenticated user's monthly tree snapshot");
        Description(b => { b.Produces<TreeMonthSnapshot>(200); b.Produces(400); b.Produces(401); b.Produces(404); });
    }

    public override async Task<IResult> ExecuteAsync(TreeMonthRequest request, CancellationToken ct)
    {
        if (current.UserId is not Guid userId) return Results.Unauthorized();
        HttpContext.Response.Headers.CacheControl = "no-store";
        if (request.Month.Length != 7 || !DateOnly.TryParseExact(request.Month + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
            return Results.BadRequest();
        var result = await reader.GetAsync(userId, month, ct);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }
}
