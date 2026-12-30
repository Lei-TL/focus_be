using Application.SessionModule.Contracts;
using FastEndpoints;
using FluentValidation;
namespace WebApis.Endpoints.SessionModule.Events;

// D2: validate toàn lô trước ghi — một phần tử sai thì 400, không ghi một phần.
// Rule con chỉ chạy khi rule cha (non-null, 1–200, phần tử non-null) đã đạt nên
// không NRE thay vì trả 500 khi gặp null.
public sealed class RecordSessionEventsValidator : Validator<RecordSessionEventsRequest>
{
    public RecordSessionEventsValidator()
    {
        RuleFor(x => x.Events).NotNull()
            .Must(e => e is not null && e.Count is >= 1 and <= 200 && e.All(x => x is not null))
            .WithMessage("Events must contain 1-200 non-null items.")
            .DependentRules(() => {
                RuleForEach(x => x.Events).ChildRules(eventRules => {
                    eventRules.RuleFor(e => e.ClientEventId).NotEmpty();
                    eventRules.RuleFor(e => e.Type).NotEmpty().Must(SessionEnums.IsEventType)
                        .WithMessage("Type must be one of: " + SessionEnums.EventTypes);
                    eventRules.RuleFor(e => e.Source).NotEmpty().Must(SessionEnums.IsEventSource)
                        .WithMessage("Source must be one of: " + SessionEnums.EventSources);
                    eventRules.RuleFor(e => e.ClientTs).NotNull();
                });
            });
    }
}
