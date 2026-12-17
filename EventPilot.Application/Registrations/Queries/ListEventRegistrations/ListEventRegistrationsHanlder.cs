using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Abstractions.Models;
using EventPilot.Application.Events.Interfaces;
using EventPilot.Application.Registrations.Common.Exceptions;
using EventPilot.Application.Registrations.Dtos;
using EventPilot.Application.Registrations.Interfaces;
using EventPilot.Application.Workspaces;
using EventPilot.Domain.Entities;
using MediatR;

namespace EventPilot.Application.Registrations.Queries.ListEventRegistrations;

// Any member of the event's workspace, Viewers included, may read its attendee list.
public sealed class ListEventRegistrationsHandler(
    IEventRepository events, IRegistrationRepository registrations, IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<ListEventRegistrationsQuery, PagedResult<ListEventRegistrationsDto>>
{
    public async Task<PagedResult<ListEventRegistrationsDto>> Handle(ListEventRegistrationsQuery request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Viewer, ct);
        var ev = await events.GetByIdAsync(request.EventId, ct);
        if (ev is null || ev.WorkspaceId != request.WorkspaceId)
            throw new NotFoundException("Event not found.");
        return await registrations.ListByEventAsync(request.EventId, request.PageNumber, request.PageSize, ct);
    }
}
