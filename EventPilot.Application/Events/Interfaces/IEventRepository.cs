using EventPilot.Application.Abstractions.Models;
using EventPilot.Application.Events.Dtos;
using EventPilot.Application.Events.Queries;
using EventPilot.Domain.Entities;

namespace EventPilot.Application.Events.Interfaces;

public interface IEventRepository
{
    Task<Event?> GetByIdAsync(Guid id, CancellationToken ct);
    // Published events are public; drafts and cancelled events are visible to members of the event's workspace.
    Task<EventDto?> GetDetailsAsync(Guid id, int? viewerId, CancellationToken ct);
    Task<bool> ExistsAsync(Guid id, CancellationToken ct);
    // Fails with 404 if the event's workspace was deleted meanwhile.
    Task<Guid> CreateEventAsync(Event ev, CancellationToken ct);
    Task<PagedResult<EventDto>> ListByWorkspaceAsync(Guid workspaceId, ListEventQuery query, CancellationToken ct);
    Task<PagedResult<EventDto>> ListPublishedAsync(ListEventQuery query, CancellationToken ct);
    // Both fail with 404 when the event does not belong to the workspace.
    Task DeleteEventAsync(Guid workspaceId, Guid eventId, CancellationToken ct);
    Task UpdateAsync(Guid workspaceId, Guid eventId, WorkspaceRole callerRole, UpdateEventDto dto, CancellationToken ct);
}
