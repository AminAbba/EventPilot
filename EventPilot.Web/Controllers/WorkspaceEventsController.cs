using EventPilot.Application.Abstractions.Models;
using EventPilot.Application.Common.Models;
using EventPilot.Application.Events.Commands.CreateEvent;
using EventPilot.Application.Events.Commands.DeleteEvent;
using EventPilot.Application.Events.Commands.UpdateEvent;
using EventPilot.Application.Events.Dtos;
using EventPilot.Application.Events.Queries;
using EventPilot.Application.Registrations.Dtos;
using EventPilot.Application.Registrations.Queries.ListEventRegistrations;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EventPilot.Web.Controllers;

// A workspace's events. Every member can read them and their attendee lists;
// Owners, Admins and Organizers can create, edit and delete any of them.
[Authorize]
[ApiController]
[Route("api/workspaces/{workspaceId:guid}/events")]
public sealed class WorkspaceEventsController(IMediator mediator) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType(typeof(ApiResult<Guid>), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromRoute] Guid workspaceId, [FromBody] CreateEventDto ev, CancellationToken ct)
    {
        var id = await mediator.Send(new CreateEventCommand(workspaceId, ev), ct);
        return Created($"/api/events/{id}", ApiResult<Guid>.Success(id, "Event created successfully"));
    }

    [HttpGet]
    [ProducesResponseType(typeof(ApiResult<PagedResult<EventDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromRoute] Guid workspaceId, [FromQuery] ListEventQuery filters, CancellationToken ct)
    {
        var result = await mediator.Send(new ListWorkspaceEventsQuery(workspaceId, filters.PageNumber, filters.PageSize,
            filters.Search, filters.Price), ct);
        return Ok(ApiResult<PagedResult<EventDto>>.Success(result));
    }

    [HttpPut("{eventId:guid}")]
    public async Task<IActionResult> Update([FromRoute] Guid workspaceId, [FromRoute] Guid eventId,
        [FromBody] UpdateEventDto dto, CancellationToken ct)
    {
        await mediator.Send(new UpdateEventCommand(workspaceId, eventId, dto), ct);
        return Ok(ApiResult.Success("Event updated successfully"));
    }

    [HttpDelete("{eventId:guid}")]
    public async Task<IActionResult> Delete([FromRoute] Guid workspaceId, [FromRoute] Guid eventId, CancellationToken ct)
    {
        await mediator.Send(new DeleteEventCommand(workspaceId, eventId), ct);
        return Ok(ApiResult.Success("Event deleted successfully"));
    }

    [HttpGet("{eventId:guid}/registrations")]
    [ProducesResponseType(typeof(ApiResult<PagedResult<ListEventRegistrationsDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Registrations([FromRoute] Guid workspaceId, [FromRoute] Guid eventId, CancellationToken ct,
        [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 20)
    {
        var result = await mediator.Send(new ListEventRegistrationsQuery(workspaceId, eventId, pageNumber, pageSize), ct);
        return Ok(ApiResult<PagedResult<ListEventRegistrationsDto>>.Success(result));
    }
}
