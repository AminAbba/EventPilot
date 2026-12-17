using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Events.Interfaces;
using EventPilot.Application.Workspaces;
using EventPilot.Domain.Entities;
using MediatR;

namespace EventPilot.Application.Events.Commands.DeleteEvent;

public class DeleteEventCommandHandler(IEventRepository events, IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<DeleteEventCommand>
{
    public async Task Handle(DeleteEventCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Organizer, cancellationToken);
        await events.DeleteEventAsync(request.WorkspaceId, request.EventId, cancellationToken);
    }
}
