using EventPilot.Application.Events.Dtos;
using MediatR;

namespace EventPilot.Application.Events.Commands.UpdateEvent;

public sealed record UpdateEventCommand(Guid WorkspaceId, Guid EventId, UpdateEventDto updateEventDto) : IRequest;
