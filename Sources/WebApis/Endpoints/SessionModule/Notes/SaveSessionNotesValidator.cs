using FastEndpoints;
using FluentValidation;
namespace WebApis.Endpoints.SessionModule.Notes;

public sealed class SaveSessionNotesValidator : Validator<SaveSessionNotesRequest>
{
    public SaveSessionNotesValidator()
    {
        RuleFor(x => x.Version).NotNull().GreaterThanOrEqualTo(0);
        RuleFor(x => x.ContextVersion).NotNull().When(x => x.HasNextAction);
        RuleFor(x => x.ContextVersion).GreaterThanOrEqualTo(0);
        RuleFor(x => x).Must(x => x.HasQuickNote || x.HasDone || x.HasNextAction)
            .WithMessage("At least one note field must be supplied.");
        RuleFor(x => x.QuickNote).MaximumLength(2000).Must(ValidText);
        RuleFor(x => x.Done).MaximumLength(2000).Must(ValidText);
        RuleFor(x => x.NextAction).MaximumLength(500).Must(ValidText);
    }

    private static bool ValidText(string? value) => value is null || !value.Contains('\0');
}
