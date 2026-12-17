using EventPilot.Application.Common.Models;
using EventPilot.Application.Registrations.Commands.CreateRegistration;
using EventPilot.Application.Registrations.Commands.CancelRegistration;
using EventPilot.Application.Registrations.Dtos;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EventPilot.Web.Controllers;

[Authorize]
[ApiController]
[Route("api/events/{eventId:guid}/registrations")]
public sealed class RegistrationsController : ControllerBase
{
    private readonly IMediator _mediator;

    public RegistrationsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [HttpPost()]
    public async Task<IActionResult> RegisterForEvent(
    [FromRoute] Guid eventId,
    CancellationToken ct)
    {
        var command = new CreateRegistrationCommand(eventId);

        var result = await _mediator.Send(command, ct);


        return Ok(ApiResult<RegistrationResponse>.Success(result, "Registration confirmed."));
    }
    [HttpDelete("me")]
    public async Task<IActionResult> Cancel([FromRoute] Guid eventId, CancellationToken ct)
    {
        var result = await _mediator.Send(new CancelRegistrationCommand(eventId), ct);
        return Ok(ApiResult<RegistrationResponse>.Success(result, "Registration cancelled."));
    }
}
