using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Abstractions.Models;
using EventPilot.Application.Registrations.Common.Exceptions;
using EventPilot.Domain.Entities;
using FluentValidation;
using MediatR;

namespace EventPilot.Application.Workspaces;

public sealed record MemberRoleRequest(WorkspaceRole Role);

public sealed record ListMembersQuery(Guid WorkspaceId, int PageNumber = 1, int PageSize = 20)
    : IRequest<PagedResult<WorkspaceMemberDto>>;
public sealed record ChangeMemberRoleCommand(Guid WorkspaceId, int UserId, WorkspaceRole Role) : IRequest;
// Removing yourself is leaving the workspace.
public sealed record RemoveMemberCommand(Guid WorkspaceId, int UserId) : IRequest;

public sealed class ListMembersQueryValidator : AbstractValidator<ListMembersQuery>
{
    public ListMembersQueryValidator()
    {
        RuleFor(x => x.PageNumber).GreaterThan(0);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x).Must(x => ((long)x.PageNumber - 1) * x.PageSize <= int.MaxValue)
            .WithMessage("The requested page is too large.");
    }
}

public sealed class ChangeMemberRoleCommandValidator : AbstractValidator<ChangeMemberRoleCommand>
{
    public ChangeMemberRoleCommandValidator() => RuleFor(x => x.Role).Must(WorkspaceAccess.IsAssignable)
        .WithMessage("Role must be Admin (1), Organizer (2) or Viewer (3). Ownership moves only by transfer.");
}

public sealed class ListMembersHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<ListMembersQuery, PagedResult<WorkspaceMemberDto>>
{
    public async Task<PagedResult<WorkspaceMemberDto>> Handle(ListMembersQuery request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Viewer, ct);
        return await workspaces.ListMembersAsync(request.WorkspaceId, request.PageNumber, request.PageSize, ct);
    }
}

public sealed class ChangeMemberRoleHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<ChangeMemberRoleCommand>
{
    public async Task Handle(ChangeMemberRoleCommand request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var actorRole = await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Admin, ct);
        var targetRole = await workspaces.GetRoleAsync(request.WorkspaceId, request.UserId, ct)
            ?? throw new NotFoundException("Member not found.");
        WorkspaceAccess.EnsureCanChangeRole(actorRole, targetRole);
        await workspaces.ChangeMemberRoleAsync(request.WorkspaceId, request.UserId, request.Role, ct);
    }
}

public sealed class RemoveMemberHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<RemoveMemberCommand>
{
    public async Task Handle(RemoveMemberCommand request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var actorRole = await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Viewer, ct);
        var removingSelf = request.UserId == userId;
        var targetRole = removingSelf ? actorRole : await workspaces.GetRoleAsync(request.WorkspaceId, request.UserId, ct);
        // Only Owners and Admins learn whether someone else is a member.
        if (targetRole is null)
        {
            WorkspaceAccess.Require(actorRole, WorkspaceRole.Admin);
            throw new NotFoundException("Member not found.");
        }
        WorkspaceAccess.EnsureCanRemove(actorRole, removingSelf, targetRole.Value);
        await workspaces.RemoveMemberAsync(request.WorkspaceId, request.UserId, ct);
    }
}
