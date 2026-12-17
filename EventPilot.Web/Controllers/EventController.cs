using EventPilot.Application.Abstractions.Models;
using EventPilot.Application.Common.Models;
using EventPilot.Application.Events.Dtos;
using EventPilot.Application.Events.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EventPilot.Web.Controllers;

// Public discovery and details. Event management lives under /api/workspaces/{workspaceId}/events.
[Authorize]
[ApiController]
[Route("api/events")]
public sealed class EventsController : ControllerBase
{
    private readonly IMediator _mediator;

    public EventsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [AllowAnonymous]
    [HttpGet]
    [ProducesResponseType(typeof(ApiResult<PagedResult<EventDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] ListEventQuery query, CancellationToken ct)
    {
        var result = await _mediator.Send(query, ct);

        return Ok(ApiResult<PagedResult<EventDto>>.Success(result));
    }

    // Published events are public; members of the event's workspace also see its drafts and cancelled events.
    [AllowAnonymous]
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ApiResult<EventDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetEventByIdQuery(id), ct);
        return Ok(ApiResult<EventDto>.Success(result));
    }
}
