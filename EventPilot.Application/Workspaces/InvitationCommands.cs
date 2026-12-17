using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Abstractions.Email;
using EventPilot.Domain.Entities;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EventPilot.Application.Workspaces;

public sealed record InvitationRequest(string Email, WorkspaceRole Role);
// EmailSent is false when delivery failed; the invitation still exists and can be resent.
public sealed record InvitationSentResult(WorkspaceInvitationDto Invitation, bool EmailSent);

public sealed record InviteMemberCommand(Guid WorkspaceId, string Email, WorkspaceRole Role) : IRequest<InvitationSentResult>;
public sealed record ListInvitationsQuery(Guid WorkspaceId) : IRequest<IReadOnlyList<WorkspaceInvitationDto>>;
public sealed record RevokeInvitationCommand(Guid WorkspaceId, Guid InvitationId) : IRequest;
public sealed record ResendInvitationCommand(Guid WorkspaceId, Guid InvitationId) : IRequest<InvitationSentResult>;
public sealed record AcceptInvitationCommand(string Token) : IRequest<AcceptedInvitation>;

public static class InvitationTokens
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    // 256 random bits, URL-safe. Only the hash is stored, so a database leak cannot be used to accept invitations.
    public static (string Token, byte[] Hash) Create()
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return (token, Hash(token));
    }

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}

public sealed class InviteMemberCommandValidator : AbstractValidator<InviteMemberCommand>
{
    public InviteMemberCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(256).EmailAddress();
        RuleFor(x => x.Role).Must(WorkspaceAccess.IsAssignable)
            .WithMessage("Role must be Admin (1), Organizer (2) or Viewer (3). Ownership moves only by transfer.");
    }
}

public sealed class AcceptInvitationCommandValidator : AbstractValidator<AcceptInvitationCommand>
{
    public AcceptInvitationCommandValidator() => RuleFor(x => x.Token).NotEmpty().MaximumLength(200);
}

public sealed class InvitationMailer(IEmailSender email, IOptions<FrontendLinkOptions> frontend, ILogger<InvitationMailer> logger)
{
    public async Task<bool> SendAsync(WorkspaceInvitationDto invitation, string token, CancellationToken ct)
    {
        // The React app owns this route and posts the token to POST /api/invitations/accept.
        var link = new Uri(new Uri(frontend.Value.BaseUrl), "invitations/accept").AbsoluteUri + "?token=" + token;
        try
        {
            await email.SendAsync(invitation.Email, $"You're invited to {invitation.WorkspaceName} on EventPilot",
                $"You have been invited to join the workspace \"{invitation.WorkspaceName}\" on EventPilot.\n" +
                $"Accept the invitation using this link (sign up first with this email address if you have no account):\n{link}\n" +
                $"The link expires on {invitation.ExpiresAt:yyyy-MM-dd HH:mm} UTC. If you were not expecting this, ignore this email.", ct);
            logger.LogInformation("Workspace invitation {InvitationId} delivered", invitation.Id);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Mail errors can contain credentials or the invitation link.
            logger.LogError("Workspace invitation {InvitationId} delivery failed; failure type {FailureType}",
                invitation.Id, ex.GetType().Name);
            return false;
        }
    }
}

public sealed class InviteMemberHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser, InvitationMailer mailer)
    : IRequestHandler<InviteMemberCommand, InvitationSentResult>
{
    public async Task<InvitationSentResult> Handle(InviteMemberCommand request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Admin, ct);
        var (token, hash) = InvitationTokens.Create();
        var invitation = await workspaces.CreateInvitationAsync(request.WorkspaceId, request.Email.Trim(), request.Role,
            userId, hash, DateTime.UtcNow.Add(InvitationTokens.Lifetime), ct);
        return new(invitation, await mailer.SendAsync(invitation, token, ct));
    }
}

public sealed class ListInvitationsHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<ListInvitationsQuery, IReadOnlyList<WorkspaceInvitationDto>>
{
    public async Task<IReadOnlyList<WorkspaceInvitationDto>> Handle(ListInvitationsQuery request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Admin, ct);
        return await workspaces.ListPendingInvitationsAsync(request.WorkspaceId, ct);
    }
}

public sealed class RevokeInvitationHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<RevokeInvitationCommand>
{
    public async Task Handle(RevokeInvitationCommand request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Admin, ct);
        await workspaces.RevokeInvitationAsync(request.WorkspaceId, request.InvitationId, ct);
    }
}

// Issues a new token and a fresh 7-day expiry; the previously emailed link stops working.
public sealed class ResendInvitationHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser, InvitationMailer mailer)
    : IRequestHandler<ResendInvitationCommand, InvitationSentResult>
{
    public async Task<InvitationSentResult> Handle(ResendInvitationCommand request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Admin, ct);
        var (token, hash) = InvitationTokens.Create();
        var invitation = await workspaces.RenewInvitationAsync(request.WorkspaceId, request.InvitationId, hash,
            DateTime.UtcNow.Add(InvitationTokens.Lifetime), ct);
        return new(invitation, await mailer.SendAsync(invitation, token, ct));
    }
}

// The caller must be signed in with the invited email address.
public sealed class AcceptInvitationHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<AcceptInvitationCommand, AcceptedInvitation>
{
    public Task<AcceptedInvitation> Handle(AcceptInvitationCommand request, CancellationToken ct) =>
        workspaces.AcceptInvitationAsync(InvitationTokens.Hash(request.Token), currentUser.RequireUserId(), ct);
}
