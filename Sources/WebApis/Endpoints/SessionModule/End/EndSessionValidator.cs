using Application.SessionModule.Contracts;
using FastEndpoints;
using FluentValidation;
namespace WebApis.Endpoints.SessionModule.End;

public sealed class EndSessionValidator : Validator<EndSessionRequest>
{
    public EndSessionValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().Must(SessionEnums.IsEndReason)
            .WithMessage("Reason must be one of: " + SessionEnums.EndReasons);
    }
}
