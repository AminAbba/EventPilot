namespace EventPilot.Application.Abstractions.Auth;

public static class CurrentUserExtensions
{
    // The caller's account ID from the validated token; never a client-supplied ID.
    public static int RequireUserId(this ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId is int id && id > 0
            ? id
            : throw new UnauthorizedAccessException("Authentication required.");
}
