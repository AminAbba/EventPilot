using EventPilot.Application.Common.Exceptions;
using EventPilot.Application.Registrations.Common.Exceptions;
using EventPilot.Domain.Entities;

namespace EventPilot.Application.Workspaces;

// Workspace permission rules. Lower WorkspaceRole values carry more authority:
// Owner > Admin > Organizer > Viewer. Membership is read from the database on every request,
// so a role change applies immediately without a new login.
public static class WorkspaceAccess
{
    // A non-member gets 404, so a workspace's existence is not revealed to outsiders.
    public static WorkspaceRole Require(WorkspaceRole? callerRole, WorkspaceRole minimum)
    {
        if (callerRole is not WorkspaceRole role)
            throw new NotFoundException("Workspace not found.");
        if (role > minimum)
            throw new ForbiddenException(minimum switch
            {
                WorkspaceRole.Owner => "Only the workspace Owner can do this.",
                WorkspaceRole.Admin => "Only workspace Owners and Admins can do this.",
                _ => "Your workspace role does not allow managing events."
            });
        return role;
    }

    public static async Task<WorkspaceRole> RequireAsync(IWorkspaceRepository workspaces, Guid workspaceId,
        int userId, WorkspaceRole minimum, CancellationToken ct) =>
        Require(await workspaces.GetRoleAsync(workspaceId, userId, ct), minimum);

    public static bool CanManageEvents(WorkspaceRole role) => role <= WorkspaceRole.Organizer;

    // Roles that can be granted by invitation or role change; Owner moves only by ownership transfer.
    public static bool IsAssignable(WorkspaceRole role) =>
        role is WorkspaceRole.Admin or WorkspaceRole.Organizer or WorkspaceRole.Viewer;

    public static void EnsureCanChangeRole(WorkspaceRole actorRole, WorkspaceRole targetRole)
    {
        Require(actorRole, WorkspaceRole.Admin);
        if (targetRole == WorkspaceRole.Owner)
            throw new ForbiddenException("The Owner's role changes only by transferring ownership.");
    }

    public static void EnsureCanRemove(WorkspaceRole actorRole, bool removingSelf, WorkspaceRole targetRole)
    {
        if (removingSelf)
        {
            if (actorRole == WorkspaceRole.Owner)
                throw new BusinessRuleException("The Owner must transfer ownership before leaving the workspace.");
            return;
        }
        Require(actorRole, WorkspaceRole.Admin);
        if (targetRole == WorkspaceRole.Owner)
            throw new ForbiddenException("The Owner cannot be removed from the workspace.");
    }
}
