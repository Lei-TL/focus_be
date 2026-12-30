using Application.UserModule.Contracts;
using Application.UserModule.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Mvc;
namespace WebApis.Endpoints.UserModule.Refresh;

public sealed class RefreshEndpoint(AuthApplicationService service) : Endpoint<RefreshRequest, IResult>
{
    public override void Configure()
    {
        Post("/auth/refresh");
        AllowAnonymous();
        Options(x => x.RequireRateLimiting("auth"));
        Summary(s => { s.Summary = "Rotate the refresh token for a new token pair"; });
        Description(b =>
        {
            b.Produces<TokenPair>(200);
            b.Produces<HttpValidationProblemDetails>(400);
            b.Produces(401);
            b.Produces(429);
        });
    }
    public override async Task<IResult> ExecuteAsync(RefreshRequest request, CancellationToken ct)
    {
        var tokens = await service.RefreshAsync(request.RefreshToken, ct);
        return tokens is null ? Results.Unauthorized() : Results.Ok(tokens);
    }
}
