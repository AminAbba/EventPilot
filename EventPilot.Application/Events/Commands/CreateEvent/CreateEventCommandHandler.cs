using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Events.Interfaces;
using EventPilot.Application.Workspaces;
using EventPilot.Domain.Entities;
using MediatR;

namespace EventPilot.Application.Events.Commands.CreateEvent;

public class CreateEventCommandHandler(ICurrentUser currentUser, IWorkspaceRepository workspaces, IEventRepository events)
    : IRequestHandler<CreateEventCommand, Guid>
{
    public async Task<Guid> Handle(CreateEventCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Organizer, cancellationToken);

        var entity = new Event
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            OrganizerUserId = userId,
            Title = request.ev.Title,
            Description = request.ev.Description,
            Location = request.ev.Location,
            StartAt = request.ev.StartAt,
            EndAt = request.ev.EndAt,
            Capacity = request.ev.Capacity,
            Category = request.ev.Category,
            Status = request.ev.Status,
            Price = request.ev.Price
        };

        return await events.CreateEventAsync(entity, cancellationToken);
    }
}
