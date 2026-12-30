using FastEndpoints;
using FluentValidation;
namespace WebApis.Endpoints.SessionModule.Start;

// D1: plannedSeconds nullable; có giá trị phải trong 900–5400 giây.
// Thiếu/null thì service dùng DefaultSessionMinutes của user đổi sang giây.
public sealed class StartSessionValidator : Validator<StartSessionRequest>
{
    public StartSessionValidator()
    {
        RuleFor(x => x.PlannedSeconds).InclusiveBetween(900, 5400)
            .When(x => x.PlannedSeconds.HasValue);
    }
}
