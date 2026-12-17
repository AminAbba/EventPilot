using EventPilot.Application.Abstractions.Models;
using EventPilot.Application.Common.Models;
using EventPilot.Application.Workspaces;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EventPilot.Web.Controllers;

// Workspaces, their members and their invitations. A caller who is not a member of the
// workspace gets 404; a member whose role is too low gets 403.
[Authorize]
[ApiController]
[Route("api/workspaces")]
public sealed class WorkspacesController(IMediator mediator) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType(typeof(ApiResult<Guid>), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] WorkspaceNameRequest request, CancellationToken ct)
    {
        var id = await mediator.Send(new CreateWorkspaceCommand(request.Name), ct);
        return Created($"/api/workspaces/{id}", ApiResult<Guid>.Success(id, "Workspace created. You are its Owner."));
    }

    [HttpGet]
    [ProducesResponseType(typeof(ApiResult<IReadOnlyList<WorkspaceDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Mine(CancellationToken ct) =>
        Ok(ApiResult<IReadOnlyList<WorkspaceDto>>.Success(await mediator.Send(new ListMyWorkspacesQuery(), ct)));

    [HttpGet("{workspaceId:guid}")]
    [ProducesResponseType(typeof(ApiResult<WorkspaceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get([FromRoute] Guid workspaceId, CancellationToken ct) =>
        Ok(ApiResult<WorkspaceDto>.Success(await mediator.Send(new GetWorkspaceQuery(workspaceId), ct)));

    [HttpPatch("{workspaceId:guid}")]
    public async Task<IActionResult> Rename([FromRoute] Guid workspaceId, [FromBody] WorkspaceNameRequest request, CancellationToken ct)
    {
        await mediator.Send(new RenameWorkspaceCommand(workspaceId, request.Name), ct);
        return Ok(ApiResult.Success("Workspace renamed."));
    }

    // Owner only. Cancels the workspace's events that have not ended, with their registrations.
    [HttpDelete("{workspaceId:guid}")]
    [ProducesResponseType(typeof(ApiResult<WorkspaceDeletionResult>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Delete([FromRoute] Guid workspaceId, CancellationToken ct) =>
        Ok(ApiResult<WorkspaceDeletionResult>.Success(await mediator.Send(new DeleteWorkspaceCommand(workspaceId), ct),
            "Workspace deleted."));

    // Owner only. The new Owner must be a member; the previous Owner becomes an Admin.
    [HttpPost("{workspaceId:guid}/ownership")]
    public async Task<IActionResult> TransferOwnership([FromRoute] Guid workspaceId, [FromBody] TransferOwnershipRequest request,
        CancellationToken ct)
    {
        await mediator.Send(new TransferOwnershipCommand(workspaceId, request.UserId), ct);
        return Ok(ApiResult.Success("Ownership transferred. You are now an Admin."));
    }

    [HttpGet("{workspaceId:guid}/members")]
    [ProducesResponseType(typeof(ApiResult<PagedResult<WorkspaceMemberDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Members([FromRoute] Guid workspaceId, CancellationToken ct,
        [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 20) =>
        Ok(ApiResult<PagedResult<WorkspaceMemberDto>>.Success(
            await mediator.Send(new ListMembersQuery(workspaceId, pageNumber, pageSize), ct)));

    [HttpPatch("{workspaceId:guid}/members/{userId:int}")]
    public async Task<IActionResult> ChangeRole([FromRoute] Guid workspaceId, [FromRoute] int userId,
        [FromBody] MemberRoleRequest request, CancellationToken ct)
    {
        await mediator.Send(new ChangeMemberRoleCommand(workspaceId, userId, request.Role), ct);
        return Ok(ApiResult.Success("Member role changed."));
    }

    // Owners and Admins remove others; any member except the Owner can remove themself (leave).
    [HttpDelete("{workspaceId:guid}/members/{userId:int}")]
    public async Task<IActionResult> RemoveMember([FromRoute] Guid workspaceId, [FromRoute] int userId, CancellationToken ct)
    {
        await mediator.Send(new RemoveMemberCommand(workspaceId, userId), ct);
        return Ok(ApiResult.Success("Member removed."));
    }

    [HttpPost("{workspaceId:guid}/invitations")]
    [ProducesResponseType(typeof(ApiResult<InvitationSentResult>), StatusCodes.Status201Created)]
    public async Task<IActionResult> Invite([FromRoute] Guid workspaceId, [FromBody] InvitationRequest request, CancellationToken ct)
    {
        var result = await mediator.Send(new InviteMemberCommand(workspaceId, request.Email, request.Role), ct);
        return Created($"/api/workspaces/{workspaceId}/invitations", ApiResult<InvitationSentResult>.Success(result,
            result.EmailSent ? "Invitation sent." : "Invitation created, but the email could not be delivered. Resend it later."));
    }

    [HttpGet("{workspaceId:guid}/invitations")]
    [ProducesResponseType(typeof(ApiResult<IReadOnlyList<WorkspaceInvitationDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Invitations([FromRoute] Guid workspaceId, CancellationToken ct) =>
        Ok(ApiResult<IReadOnlyList<WorkspaceInvitationDto>>.Success(await mediator.Send(new ListInvitationsQuery(workspaceId), ct)));

    [HttpDelete("{workspaceId:guid}/invitations/{invitationId:guid}")]
    public async Task<IActionResult> Revoke([FromRoute] Guid workspaceId, [FromRoute] Guid invitationId, CancellationToken ct)
    {
        await mediator.Send(new RevokeInvitationCommand(workspaceId, invitationId), ct);
        return Ok(ApiResult.Success("Invitation revoked."));
    }

    // Issues a new link with a fresh 7-day expiry; the previous link stops working.
    [HttpPost("{workspaceId:guid}/invitations/{invitationId:guid}/resend")]
    [ProducesResponseType(typeof(ApiResult<InvitationSentResult>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Resend([FromRoute] Guid workspaceId, [FromRoute] Guid invitationId, CancellationToken ct)
    {
        var result = await mediator.Send(new ResendInvitationCommand(workspaceId, invitationId), ct);
        return Ok(ApiResult<InvitationSentResult>.Success(result,
            result.EmailSent ? "Invitation resent." : "The email could not be delivered. Try again later."));
    }
}
