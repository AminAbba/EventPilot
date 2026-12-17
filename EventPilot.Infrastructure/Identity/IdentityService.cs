using System.Data;
using System.Text;
using EventPilot.Application.Abstractions;
using EventPilot.Application.Users.Commands.DeleteAccount;
using EventPilot.Domain.Entities;
using EventPilot.Domain.Enums;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Abstractions.Email;
using EventPilot.Application.Registrations.Common.Exceptions;
using EventPilot.Application.Users.Dtos;
using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using EventPilot.Infrastructure.Persistence;

namespace EventPilot.Infrastructure.Identity;

public sealed class IdentityService(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    IJwtTokenGenerator tokens,
    IEmailSender emailSender,
    ILogger<IdentityService> logger,
    EventPilotDbContext db) : IIdentityService
{
    public async Task<int> CreateUserAsync(string email, string password, string firstName, string lastName,
        string? avatarUrl, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = new ApplicationUser
        {
            UserName = email.Trim(),
            Email = email.Trim(),
            FirstName = firstName.Trim(),
            LastName = lastName.Trim(),
            AvatarUrl = avatarUrl
        };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        EnsureSucceeded(await users.CreateAsync(user, password));
        EnsureSucceeded(await users.AddToRoleAsync(user, AppRoles.User));
        await transaction.CommitAsync(ct);
        logger.LogInformation("Account created for user {UserId}", user.Id);
        return user.Id;
    }

    public async Task<LoginResult> LoginAsync(string email, string password, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null || !(await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true)).Succeeded)
        {
            logger.LogWarning("Login rejected");
            return new LoginResult { Succeeded = false, Error = "Invalid credentials." };
        }
        var roles = await users.GetRolesAsync(user);
        var securityStamp = await users.GetSecurityStampAsync(user);
        var token = tokens.GenerateToken(user.Id, user.Email!, roles, securityStamp);
        logger.LogInformation("Login succeeded for user {UserId}", user.Id);
        return new LoginResult
        {
            Succeeded = true,
            AccessToken = token.Token,
            ExpiresAtUtc = token.ExpiresAtUtc,
            UserId = user.Id,
            Email = user.Email
        };
    }

    public async Task LogoutAsync(int userId, CancellationToken ct)
    {
        var user = await RequiredUser(userId, ct);
        EnsureSucceeded(await users.UpdateSecurityStampAsync(user));
        logger.LogInformation("All sessions revoked for user {UserId}", user.Id);
    }

    public async Task SendPasswordResetLinkAsync(string email, string resetLinkBase, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null)
            return;
        var rawToken = await users.GeneratePasswordResetTokenAsync(user);
        var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(rawToken));
        // resetLinkBase is the frontend base URL (with a trailing slash); the React app owns this route.
        var resetPage = new Uri(new Uri(resetLinkBase), "reset-password");
        var link = QueryHelpers.AddQueryString(resetPage.AbsoluteUri, new Dictionary<string, string?>
        {
            ["email"] = user.Email,
            ["token"] = token
        });
        try
        {
            await emailSender.SendAsync(user.Email!, "Reset your EventPilot password",
                $"Reset your password using this link:\n{link}\nIf you did not request this, ignore this email.", ct);
            logger.LogInformation("Password reset message delivered for user {UserId}", user.Id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Mail errors can contain credentials or reset links.
            logger.LogError("Password reset delivery failed for user {UserId}; failure type {FailureType}",
                user.Id, ex.GetType().Name);
        }
    }

    public async Task ResetPasswordAsync(string email, string token, string newPassword, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null)
            throw new ValidationException("Invalid or expired password reset request.");

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token));
        }
        catch (FormatException)
        {
            throw new ValidationException("Invalid or expired password reset request.");
        }
        var result = await users.ResetPasswordAsync(user, decoded, newPassword);
        if (result.Errors.Any(x => x.Code == "InvalidToken"))
            throw new ValidationException("Invalid or expired password reset request.");
        EnsureSucceeded(result);
        // Password reset also changes the security stamp.
        logger.LogInformation("Password reset completed; previous sessions revoked for user {UserId}", user.Id);
    }

    public async Task<MeDto> GetMeAsync(int? userId, CancellationToken ct)
    {
        var user = await RequiredUser(userId, ct);
        return new MeDto
        {
            Id = user.Id,
            Email = user.Email!,
            FirstName = user.FirstName,
            LastName = user.LastName,
            DisplayName = $"{user.FirstName} {user.LastName}".Trim(),
            Roles = (await users.GetRolesAsync(user)).ToList()
        };
    }

    public async Task UpdateUserInfo(int? userId, UpdateUserProfileDto dto, CancellationToken ct)
    {
        var user = await RequiredUser(userId, ct);
        if (dto.FirstName is not null)
            user.FirstName = dto.FirstName.Trim();
        if (dto.LastName is not null)
            user.LastName = dto.LastName.Trim();
        if (dto.PhoneNumber is not null)
            user.PhoneNumber = dto.PhoneNumber.Trim();
        EnsureSucceeded(await users.UpdateAsync(user));
        logger.LogInformation("Profile updated for user {UserId}", user.Id);
    }

    public async Task<AccountDeletionResult> DeleteAccountAsync(int userId, string password, CancellationToken ct)
    {
        var user = await RequiredUser(userId, ct);
        if (!(await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true)).Succeeded)
        {
            logger.LogWarning("Account deletion rejected for user {UserId}: password check failed", user.Id);
            throw new ValidationException("Password is incorrect, or the account is temporarily locked.");
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var result = await SoftDeleteAsync(user.Id, ct);
                logger.LogInformation(
                    "Account soft-deleted for user {UserId}; {RegistrationCount} registrations and {EventCount} events cancelled",
                    user.Id, result.RegistrationsCancelled, result.EventsCancelled);
                return result;
            }
            catch (Exception ex) when (IsDeadlock(ex) && attempt < MaxDeletionAttempts)
            {
                db.ChangeTracker.Clear();
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(10, 35) * attempt), ct);
            }
        }
    }

    private const int MaxDeletionAttempts = 3;

    // One transaction: mark the account deleted and revoke its sessions, free its seats in upcoming
    // events, and delete the workspaces it owns alone, cancelling their events that have not ended
    // (which removes them from public discovery and cancels their attendees). Its memberships of other
    // workspaces are removed. Past registrations and ended events stay as history. An account that owns
    // a workspace with other members cannot be deleted until it transfers ownership.
    private async Task<AccountDeletionResult> SoftDeleteAsync(int userId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        // The user row is written first. RegistrationSeatStore re-reads it with a locking read inside its
        // own transaction, so a registration racing this deletion waits for the commit and is then rejected.
        var marked = await db.Users.Where(x => x.Id == userId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.IsDeleted, true)
            .SetProperty(x => x.DeletedAt, now)
            .SetProperty(x => x.SecurityStamp, Guid.NewGuid().ToString("N"))
            .SetProperty(x => x.ConcurrencyStamp, Guid.NewGuid().ToString()), ct);
        if (marked != 1)
            throw new UnauthorizedAccessException("Account is no longer available.");

        var owned = await db.WorkspaceMembers
            .Where(x => x.UserId == userId && x.Role == WorkspaceRole.Owner && !x.Workspace.IsDeleted)
            .Select(x => x.WorkspaceId).ToListAsync(ct);
        foreach (var workspaceId in owned.Order())
        {
            // Writing the workspace row serializes this with invitation acceptance, so nobody joins
            // between the member check and the deletion.
            await db.Workspaces.Where(x => x.Id == workspaceId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.DeletedAt, now), ct);
            if (await db.WorkspaceMembers.AnyAsync(x => x.WorkspaceId == workspaceId && x.UserId != userId, ct))
                throw new BusinessRuleException(
                    "You own a workspace that has other members. Transfer its ownership before deleting your account.");
            await db.WorkspaceInvitations
                .Where(x => x.WorkspaceId == workspaceId && x.AcceptedAt == null && x.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        }
        await db.WorkspaceMembers.Where(x => x.UserId == userId && x.Role != WorkspaceRole.Owner).ExecuteDeleteAsync(ct);

        var eventsCancelled = await EventCancellation.CancelUnendedEventsAsync(db, owned, now, ct);
        var attending = await db.Registrations
            .Where(x => x.UserId == userId && x.Status == RegistrationStatus.Confirmed
                && !x.Event.IsDeleted && x.Event.StartAt > now)
            .Select(x => x.EventId).ToListAsync(ct);

        int registrationsCancelled = 0;
        // A stable order keeps concurrent account deletions from deadlocking each other.
        foreach (var eventId in attending.Order())
        {
            // Like every seat change, take the event row lock first. The write also advances the
            // rowversion, so versioned cache entries for this event stop being served.
            var locked = await db.Events.Where(x => x.Id == eventId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Capacity, x => x.Capacity), ct);
            if (locked != 1)
                continue; // Deleted concurrently; deleting an event already cancels its registrations.
            registrationsCancelled += await db.Registrations
                .Where(x => x.EventId == eventId && x.UserId == userId && x.Status != RegistrationStatus.Cancelled)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, RegistrationStatus.Cancelled), ct);
        }

        await transaction.CommitAsync(ct);
        return new AccountDeletionResult(registrationsCancelled, eventsCancelled);
    }

    private static bool IsDeadlock(Exception ex) =>
        ex is SqlException { Number: 1205 } || ex.InnerException is SqlException { Number: 1205 };

    private async Task<ApplicationUser> RequiredUser(int? id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (id is null || id <= 0)
            throw new UnauthorizedAccessException("Authentication required.");

        return await users.FindByIdAsync(id.Value.ToString())
            ?? throw new UnauthorizedAccessException("Account is no longer available.");
    }

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (result.Succeeded)
            return;
        if (result.Errors.Any(x => x.Code is "DuplicateEmail" or "DuplicateUserName"))
            throw new BusinessRuleException("An account with this email already exists.");
        if (result.Errors.Any(x => x.Code == "ConcurrencyFailure"))
            throw new BusinessRuleException("The account changed. Reload and retry.");
        throw new ValidationException(string.Join("; ", result.Errors.Select(x => x.Description)));
    }
}
