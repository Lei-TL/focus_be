using Application.UserModule.Contracts;
using Application.UserModule.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Mvc;
namespace WebApis.Endpoints.UserModule.Register;

public sealed class RegisterEndpoint(AuthApplicationService service) : Endpoint<RegisterRequest, IResult>
{
    public override void Configure()
    {
        Post("/auth/register");
        AllowAnonymous();
        Options(x => x.RequireRateLimiting("auth"));
        Summary(s => { s.Summary = "Register a new user account"; });
        Description(b =>
        {
            b.Produces<UserProfile>(201);
            b.Produces<HttpValidationProblemDetails>(400);
            b.Produces(409);
            b.Produces(429);
        });
    }

    public override async Task<IResult> ExecuteAsync(RegisterRequest request, CancellationToken ct)
    {
        var profile = await service.RegisterAsync(new RegisterUser(request.Email, request.Password,
            request.DisplayName, request.DefaultSessionMinutes, request.TimeZoneId), ct);
        return profile is null ? Results.Conflict(new { error = "Email already registered." })
            : Results.Created("/auth/me", profile);
    }
}
