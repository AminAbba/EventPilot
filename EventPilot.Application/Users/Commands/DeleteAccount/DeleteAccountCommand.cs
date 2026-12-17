using EventPilot.Application.Abstractions;
using EventPilot.Application.Abstractions.Auth;
using FluentValidation;
using MediatR;

namespace EventPilot.Application.Users.Commands.DeleteAccount;

// What deleting the account released: the caller's seats in upcoming events, and the events
// of workspaces the caller owned alone, which were cancelled because nobody runs them any more.
public sealed record AccountDeletionResult(int RegistrationsCancelled, int EventsCancelled);

// The current password is required so a stolen access token alone cannot delete an account.
public sealed record DeleteAccountCommand(string Password) : IRequest<AccountDeletionResult>;

public sealed class DeleteAccountCommandValidator : AbstractValidator<DeleteAccountCommand>
{
    public DeleteAccountCommandValidator() => RuleFor(x => x.Password).NotEmpty().MaximumLength(256);
}

public sealed class DeleteAccountHandler(IIdentityService identity, ICurrentUser currentUser)
    : IRequestHandler<DeleteAccountCommand, AccountDeletionResult>
{
    public Task<AccountDeletionResult> Handle(DeleteAccountCommand request, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not int id || id <= 0)
            throw new UnauthorizedAccessException("Authentication required.");
        return identity.DeleteAccountAsync(id, request.Password, ct);
    }
}
