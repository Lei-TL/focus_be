using Application.WorkItemModule.Contracts;
namespace WebApis.Endpoints.WorkItemModule.GitHub;

public sealed record IssueLookupProblem(string Code)
{
    internal static void Describe(RouteHandlerBuilder b)
    {
        b.Produces(401);
        foreach (var status in new[] { 400, 404, 429, 503 }) b.Produces<IssueLookupProblem>(status);
    }

    internal static IResult From(IssueLookupError error)
    {
        var (code, status) = error switch
        {
            IssueLookupError.InvalidLink => ("invalid_issue_link", 400),
            IssueLookupError.PullRequest => ("pull_request_not_supported", 400),
            IssueLookupError.NotPublic => ("issue_not_found", 404),
            IssueLookupError.RateLimited => ("github_rate_limited", 429),
            _ => ("github_unavailable", 503)
        };
        return Results.Json(new IssueLookupProblem(code), statusCode: status);
    }
}
