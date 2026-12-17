using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Abstractions.Models;
using EventPilot.Application.Events.Dtos;
using EventPilot.Application.Events.Interfaces;
using EventPilot.Application.Workspaces;
using EventPilot.Domain.Entities;
using MediatR;

namespace EventPilot.Application.Events.Queries;

// Every member, Viewers included, sees all of the workspace's events: drafts, cancelled and ended ones.
public sealed record ListWorkspaceEventsQuery(Guid WorkspaceId, int PageNumber = 1, int PageSize = 20,
    string? Search = null, decimal? Price = null) : IRequest<PagedResult<EventDto>>
{
    public ListEventQuery ToFilters() => new(PageNumber, PageSize, Search, Price);
}

public sealed class ListWorkspaceEventsQueryHandler(IEventRepository events, IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<ListWorkspaceEventsQuery, PagedResult<EventDto>>
{
    public async Task<PagedResult<EventDto>> Handle(ListWorkspaceEventsQuery request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Viewer, ct);
        return await events.ListByWorkspaceAsync(request.WorkspaceId, request.ToFilters(), ct);
    }
}
