using EventPilot.Application.Events.Dtos;
using MediatR;

namespace EventPilot.Application.Events.Commands.CreateEvent;

// WorkspaceId comes from the route; the body is the event.
public sealed record CreateEventCommand(Guid WorkspaceId, CreateEventDto ev) : IRequest<Guid>;
