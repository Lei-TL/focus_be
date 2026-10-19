using Application.Authentication;
using Application.UserModule.Contracts;
using Application.UserModule.Services;
using FastEndpoints;
namespace WebApis.Endpoints.UserModule.Me;

public sealed class MeEndpoint(AuthApplicationService service, ICurrentUser current) : EndpointWithoutRequest<IResult>
{
    public override void Configure()
    {
        Get("/auth/me");
        Summary(s => { s.Summary = "Get the current user profile"; });
        Description(b =>
        {
            b.Produces<UserProfile>(200);
            b.Produces(401);
        });
    }
    public override async Task<IResult> ExecuteAsync(CancellationToken ct)
    {
        if (current.UserId is not Guid id) return Results.Unauthorized();
        var profile = await service.GetProfileAsync(id, ct);
        return profile is null ? Results.Unauthorized() : Results.Ok(profile);
    }
}
