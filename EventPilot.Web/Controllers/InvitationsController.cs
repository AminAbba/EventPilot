using EventPilot.Application.Common.Models;
using EventPilot.Application.Workspaces;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EventPilot.Web.Controllers;

[Authorize]
[ApiController]
[Route("api/invitations")]
public sealed class InvitationsController(IMediator mediator) : ControllerBase
{
    // The token comes from the emailed link. The caller must be signed in with the invited email address.
    [HttpPost("accept")]
    [ProducesResponseType(typeof(ApiResult<AcceptedInvitation>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Accept([FromBody] AcceptInvitationCommand command, CancellationToken ct) =>
        Ok(ApiResult<AcceptedInvitation>.Success(await mediator.Send(command, ct), "You joined the workspace."));
}
