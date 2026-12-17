using System.Data;
using EventPilot.Application.Abstractions.Models;
using EventPilot.Application.Common.Exceptions;
using EventPilot.Application.Registrations.Common.Exceptions;
using EventPilot.Application.Workspaces;
using EventPilot.Domain.Entities;
using EventPilot.Infrastructure.Persistence;
using FluentValidation;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace EventPilot.Infrastructure.Persistance.Repositories;

// Writes that add members or events, or delete the workspace, first write the workspace row
// (LockWorkspace). That serializes them per workspace and fails them once the workspace is deleted.
public sealed class WorkspaceRepository(EventPilotDbContext db) : IWorkspaceRepository
{
    private const int MaxDeadlockAttempts = 3;

    public async Task<WorkspaceRole?> GetRoleAsync(Guid workspaceId, int userId, CancellationToken ct) =>
        await db.WorkspaceMembers.AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && !x.Workspace.IsDeleted)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(ct);

    public async Task<Guid> CreateAsync(string name, int ownerUserId, CancellationToken ct)
    {
        var workspace = new Workspace { Id = Guid.NewGuid(), Name = name, CreatedAt = DateTime.UtcNow };
        workspace.Members.Add(new WorkspaceMember { UserId = ownerUserId, Role = WorkspaceRole.Owner, JoinedAt = workspace.CreatedAt });
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync(ct);
        return workspace.Id;
    }

    public async Task<IReadOnlyList<WorkspaceDto>> ListForUserAsync(int userId, CancellationToken ct) =>
        await Summaries(db.WorkspaceMembers.Where(x => x.UserId == userId && !x.Workspace.IsDeleted)
            .OrderBy(x => x.Workspace.Name).ThenBy(x => x.WorkspaceId)).ToListAsync(ct);

    public async Task<WorkspaceDto> GetAsync(Guid workspaceId, int userId, CancellationToken ct) =>
        await Summaries(db.WorkspaceMembers.Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && !x.Workspace.IsDeleted))
            .SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Workspace not found.");

    private IQueryable<WorkspaceDto> Summaries(IQueryable<WorkspaceMember> memberships) =>
        memberships.AsNoTracking().Select(x => new WorkspaceDto(x.WorkspaceId, x.Workspace.Name, x.Workspace.CreatedAt,
            x.Role, db.WorkspaceMembers.Count(m => m.WorkspaceId == x.WorkspaceId)));

    public async Task RenameAsync(Guid workspaceId, string name, CancellationToken ct)
    {
        var changed = await db.Workspaces.Where(x => x.Id == workspaceId && !x.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, name), ct);
        if (changed != 1) throw new NotFoundException("Workspace not found.");
    }

    public async Task<int> DeleteAsync(Guid workspaceId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await SoftDeleteAsync(workspaceId, ct);
            }
            catch (Exception ex) when (IsDeadlock(ex) && attempt < MaxDeadlockAttempts)
            {
                db.ChangeTracker.Clear();
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(10, 35) * attempt), ct);
            }
        }
    }

    private async Task<int> SoftDeleteAsync(Guid workspaceId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var deleted = await db.Workspaces.Where(x => x.Id == workspaceId && !x.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.DeletedAt, now), ct);
        if (deleted != 1) throw new NotFoundException("Workspace not found.");
        await db.WorkspaceInvitations
            .Where(x => x.WorkspaceId == workspaceId && x.AcceptedAt == null && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        var cancelled = await EventCancellation.CancelUnendedEventsAsync(db, [workspaceId], now, ct);
        await transaction.CommitAsync(ct);
        return cancelled;
    }

    public async Task TransferOwnershipAsync(Guid workspaceId, int ownerUserId, int newOwnerUserId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await LockWorkspace(workspaceId, ct);
        // Demote first: the database allows only one Owner per workspace.
        var demoted = await db.WorkspaceMembers
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == ownerUserId && x.Role == WorkspaceRole.Owner)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Role, WorkspaceRole.Admin), ct);
        if (demoted != 1) throw new ForbiddenException("Only the workspace Owner can do this.");
        var promoted = await db.WorkspaceMembers
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == newOwnerUserId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Role, WorkspaceRole.Owner), ct);
        if (promoted != 1) throw new NotFoundException("The new Owner must already be a member of the workspace.");
        await transaction.CommitAsync(ct);
    }

    public async Task<PagedResult<WorkspaceMemberDto>> ListMembersAsync(Guid workspaceId, int pageNumber, int pageSize, CancellationToken ct)
    {
        // The Users query filter hides soft-deleted accounts; deletion also removes their memberships.
        var members = from m in db.WorkspaceMembers.AsNoTracking()
                      join u in db.Users on m.UserId equals u.Id
                      where m.WorkspaceId == workspaceId
                      select new { m, u };
        var count = await members.CountAsync(ct);
        var items = await members.OrderBy(x => x.m.Role).ThenBy(x => x.u.Email).ThenBy(x => x.m.UserId)
            .Skip((pageNumber - 1) * pageSize).Take(pageSize)
            .Select(x => new WorkspaceMemberDto(x.m.UserId, x.u.Email!, (x.u.FirstName + " " + x.u.LastName).Trim(),
                x.m.Role, x.m.JoinedAt))
            .ToListAsync(ct);
        return PagedResult<WorkspaceMemberDto>.Create(items, pageNumber, pageSize, count);
    }

    public async Task ChangeMemberRoleAsync(Guid workspaceId, int userId, WorkspaceRole role, CancellationToken ct)
    {
        // The Role guard keeps a concurrent ownership transfer from being overwritten.
        var changed = await db.WorkspaceMembers
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.Role != WorkspaceRole.Owner && !x.Workspace.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Role, role), ct);
        if (changed != 1) throw new BusinessRuleException("The member changed. Reload and retry.");
    }

    public async Task RemoveMemberAsync(Guid workspaceId, int userId, CancellationToken ct)
    {
        var removed = await db.WorkspaceMembers
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.Role != WorkspaceRole.Owner)
            .ExecuteDeleteAsync(ct);
        if (removed != 1) throw new BusinessRuleException("The member changed. Reload and retry.");
    }

    public async Task<WorkspaceInvitationDto> CreateInvitationAsync(Guid workspaceId, string email, WorkspaceRole role,
        int invitedByUserId, byte[] tokenHash, DateTime expiresAt, CancellationToken ct)
    {
        var normalized = email.ToUpperInvariant();
        var now = DateTime.UtcNow;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await LockWorkspace(workspaceId, ct);
            var isMember = await (from m in db.WorkspaceMembers
                                  join u in db.Users on m.UserId equals u.Id
                                  where m.WorkspaceId == workspaceId && u.NormalizedEmail == normalized
                                  select m).AnyAsync(ct);
            if (isMember) throw new BusinessRuleException("This person is already a member of the workspace.");
            // A new invitation replaces any pending one for the same address.
            await db.WorkspaceInvitations
                .Where(x => x.WorkspaceId == workspaceId && x.NormalizedEmail == normalized && x.AcceptedAt == null && x.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
            var invitation = new WorkspaceInvitation
            {
                Id = Guid.NewGuid(), WorkspaceId = workspaceId, Email = email, NormalizedEmail = normalized, Role = role,
                TokenHash = tokenHash, InvitedByUserId = invitedByUserId, CreatedAt = now, ExpiresAt = expiresAt
            };
            db.WorkspaceInvitations.Add(invitation);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return await Invitation(invitation.Id, ct);
        }
        catch (DbUpdateException ex) when (SqlServerErrors.IsUniqueConstraintViolation(ex))
        {
            throw new BusinessRuleException("This person was invited at the same time. Reload and retry.");
        }
    }

    public async Task<IReadOnlyList<WorkspaceInvitationDto>> ListPendingInvitationsAsync(Guid workspaceId, CancellationToken ct) =>
        await InvitationDtos(db.WorkspaceInvitations.Where(x => x.WorkspaceId == workspaceId && x.AcceptedAt == null && x.RevokedAt == null)
            .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id)).ToListAsync(ct);

    public async Task RevokeInvitationAsync(Guid workspaceId, Guid invitationId, CancellationToken ct)
    {
        var revoked = await PendingInvitation(workspaceId, invitationId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTime.UtcNow), ct);
        if (revoked != 1) throw new NotFoundException("Invitation not found.");
    }

    public async Task<WorkspaceInvitationDto> RenewInvitationAsync(Guid workspaceId, Guid invitationId, byte[] tokenHash,
        DateTime expiresAt, CancellationToken ct)
    {
        var renewed = await PendingInvitation(workspaceId, invitationId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TokenHash, tokenHash).SetProperty(x => x.ExpiresAt, expiresAt), ct);
        if (renewed != 1) throw new NotFoundException("Invitation not found.");
        return await Invitation(invitationId, ct);
    }

    public async Task<AcceptedInvitation> AcceptInvitationAsync(byte[] tokenHash, int userId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var invitation = await db.WorkspaceInvitations.AsNoTracking()
            .Where(x => x.TokenHash == tokenHash && x.AcceptedAt == null && x.RevokedAt == null && x.ExpiresAt > now)
            .Select(x => new { x.Id, x.WorkspaceId, x.NormalizedEmail, x.Role, x.Workspace.Name })
            .SingleOrDefaultAsync(ct) ?? throw InvalidInvitation();
        // The account's current email, from the database rather than the token.
        var email = await db.Users.Where(x => x.Id == userId).Select(x => x.NormalizedEmail).SingleOrDefaultAsync(ct)
            ?? throw new UnauthorizedAccessException("Account is no longer available.");
        if (email != invitation.NormalizedEmail)
            throw new ForbiddenException("This invitation was sent to a different email address. Sign in with that address to accept it.");

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            if (!await TryLockWorkspace(invitation.WorkspaceId, ct)) throw InvalidInvitation();
            if (await db.WorkspaceMembers.AnyAsync(x => x.WorkspaceId == invitation.WorkspaceId && x.UserId == userId, ct))
                throw new BusinessRuleException("You are already a member of this workspace.");
            // Single use: a concurrent accept, revoke or resend makes this update miss.
            var claimed = await db.WorkspaceInvitations
                .Where(x => x.Id == invitation.Id && x.TokenHash == tokenHash && x.AcceptedAt == null && x.RevokedAt == null && x.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AcceptedAt, now).SetProperty(x => x.AcceptedByUserId, userId), ct);
            if (claimed != 1) throw InvalidInvitation();
            db.WorkspaceMembers.Add(new WorkspaceMember
            {
                WorkspaceId = invitation.WorkspaceId, UserId = userId, Role = invitation.Role, JoinedAt = now
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (SqlServerErrors.IsUniqueConstraintViolation(ex))
        {
            throw new BusinessRuleException("You are already a member of this workspace.");
        }
        return new AcceptedInvitation(invitation.WorkspaceId, invitation.Name, invitation.Role);
    }

    private static ValidationException InvalidInvitation() => new("Invalid or expired invitation.");

    private IQueryable<WorkspaceInvitation> PendingInvitation(Guid workspaceId, Guid invitationId) =>
        db.WorkspaceInvitations.Where(x => x.Id == invitationId && x.WorkspaceId == workspaceId
            && x.AcceptedAt == null && x.RevokedAt == null && !x.Workspace.IsDeleted);

    private Task<WorkspaceInvitationDto> Invitation(Guid id, CancellationToken ct) =>
        InvitationDtos(db.WorkspaceInvitations.Where(x => x.Id == id)).SingleAsync(ct);

    private static IQueryable<WorkspaceInvitationDto> InvitationDtos(IQueryable<WorkspaceInvitation> invitations)
    {
        var now = DateTime.UtcNow;
        return invitations.AsNoTracking().Select(x => new WorkspaceInvitationDto(x.Id, x.WorkspaceId, x.Workspace.Name,
            x.Email, x.Role, x.CreatedAt, x.ExpiresAt, x.ExpiresAt <= now));
    }

    private async Task LockWorkspace(Guid workspaceId, CancellationToken ct)
    {
        if (!await TryLockWorkspace(workspaceId, ct)) throw new NotFoundException("Workspace not found.");
    }

    private async Task<bool> TryLockWorkspace(Guid workspaceId, CancellationToken ct) =>
        await db.Workspaces.Where(x => x.Id == workspaceId && !x.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, x => x.Name), ct) == 1;

    private static bool IsDeadlock(Exception ex) =>
        ex is SqlException { Number: 1205 } || ex.InnerException is SqlException { Number: 1205 };
}
