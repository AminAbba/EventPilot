using EventPilot.Application.Events.Dtos.Validators;
using FluentValidation;

namespace EventPilot.Application.Events.Commands.UpdateEvent;

public sealed class UpdateEventCommandValidator : AbstractValidator<UpdateEventCommand>
{
    public UpdateEventCommandValidator()
    {
        RuleFor(x => x.WorkspaceId).NotEmpty();
        RuleFor(x => x.EventId).NotEmpty();
        RuleFor(x => x.updateEventDto).NotNull().SetValidator(new UpdateEventDtoValidator());
    }
}
