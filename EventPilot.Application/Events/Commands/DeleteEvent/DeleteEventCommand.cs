using MediatR;

namespace EventPilot.Application.Events.Commands.DeleteEvent;

public sealed record DeleteEventCommand(Guid WorkspaceId, Guid EventId) : IRequest;
