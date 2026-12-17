using EventPilot.Application.Abstractions.Models;
using EventPilot.Domain.Entities;

namespace EventPilot.Application.Workspaces;

public sealed record WorkspaceDto(Guid Id, string Name, DateTime CreatedAt, WorkspaceRole MyRole, int MemberCount);
public sealed record WorkspaceMemberDto(int UserId, string Email, string DisplayName, WorkspaceRole Role, DateTime JoinedAt);
public sealed record WorkspaceInvitationDto(Guid Id, Guid WorkspaceId, string WorkspaceName, string Email,
    WorkspaceRole Role, DateTime CreatedAt, DateTime ExpiresAt, bool IsExpired);
public sealed record AcceptedInvitation(Guid WorkspaceId, string WorkspaceName, WorkspaceRole Role);

public interface IWorkspaceRepository
{
    // Null when the user is not a member or the workspace is deleted.
    Task<WorkspaceRole?> GetRoleAsync(Guid workspaceId, int userId, CancellationToken ct);
    Task<Guid> CreateAsync(string name, int ownerUserId, CancellationToken ct);
    Task<IReadOnlyList<WorkspaceDto>> ListForUserAsync(int userId, CancellationToken ct);
    Task<WorkspaceDto> GetAsync(Guid workspaceId, int userId, CancellationToken ct);
    Task RenameAsync(Guid workspaceId, string name, CancellationToken ct);
    // Soft-deletes the workspace and cancels its events that have not ended. Returns the number cancelled.
    Task<int> DeleteAsync(Guid workspaceId, CancellationToken ct);
    Task TransferOwnershipAsync(Guid workspaceId, int ownerUserId, int newOwnerUserId, CancellationToken ct);
    Task<PagedResult<WorkspaceMemberDto>> ListMembersAsync(Guid workspaceId, int pageNumber, int pageSize, CancellationToken ct);
    Task ChangeMemberRoleAsync(Guid workspaceId, int userId, WorkspaceRole role, CancellationToken ct);
    Task RemoveMemberAsync(Guid workspaceId, int userId, CancellationToken ct);
    Task<WorkspaceInvitationDto> CreateInvitationAsync(Guid workspaceId, string email, WorkspaceRole role,
        int invitedByUserId, byte[] tokenHash, DateTime expiresAt, CancellationToken ct);
    Task<IReadOnlyList<WorkspaceInvitationDto>> ListPendingInvitationsAsync(Guid workspaceId, CancellationToken ct);
    Task RevokeInvitationAsync(Guid workspaceId, Guid invitationId, CancellationToken ct);
    Task<WorkspaceInvitationDto> RenewInvitationAsync(Guid workspaceId, Guid invitationId, byte[] tokenHash,
        DateTime expiresAt, CancellationToken ct);
    Task<AcceptedInvitation> AcceptInvitationAsync(byte[] tokenHash, int userId, CancellationToken ct);
}
