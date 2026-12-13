using Application.WorkItemModule.Contracts;
using FluentValidation;
namespace WebApis.Endpoints.WorkItemModule;

internal sealed class WorkItemDevContextValidator : AbstractValidator<WorkItemDevContextInput>
{
    public WorkItemDevContextValidator()
    {
        RuleFor(x => x.ProjectName).OptionalText(120);
        RuleFor(x => x.IssueKey).OptionalText(64);
        RuleFor(x => x.BranchName).OptionalText(255);
        RuleFor(x => x.FilePath).OptionalText(512);
        RuleFor(x => x.NextAction).OptionalText(500);
    }
}

internal static class WorkItemTextRules
{
    public static IRuleBuilderOptions<T, string?> OptionalText<T>(this IRuleBuilder<T, string?> rule, int maxLength) =>
        rule.MaximumLength(maxLength).Must(value => value is null || !value.Contains('\0'))
            .WithMessage("{PropertyName} must not contain a null character.");
}
