using Application.UserModule.Contracts;
using Application.UserModule.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Mvc;
namespace WebApis.Endpoints.UserModule.Login;

public sealed class LoginEndpoint(AuthApplicationService service) : Endpoint<LoginRequest, IResult>
{
    public override void Configure()
    {
        Post("/auth/login");
        AllowAnonymous();
        Options(x => x.RequireRateLimiting("auth"));
        Summary(s => { s.Summary = "Log in with email and password"; });
        Description(b =>
        {
            b.Produces<TokenPair>(200);
            b.Produces<HttpValidationProblemDetails>(400);
            b.Produces(401);
            b.Produces(429);
        });
    }
    public override async Task<IResult> ExecuteAsync(LoginRequest request, CancellationToken ct)
    {
        var tokens = await service.LoginAsync(request.Email, request.Password, ct);
        return tokens is null ? Results.Unauthorized() : Results.Ok(tokens);
    }
}
