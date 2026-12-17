using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Events.Interfaces;
using EventPilot.Application.Workspaces;
using EventPilot.Domain.Entities;
using MediatR;

namespace EventPilot.Application.Events.Commands.UpdateEvent;

public class UpdateEventCommandHandler(IEventRepository events, IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<UpdateEventCommand>
{
    public async Task Handle(UpdateEventCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUser.RequireUserId();
        var role = await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Organizer, cancellationToken);
        await events.UpdateAsync(request.WorkspaceId, request.EventId, role, request.updateEventDto, cancellationToken);
    }
}
