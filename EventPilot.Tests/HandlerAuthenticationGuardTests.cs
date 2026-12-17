using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Auth.Commands.Logout;
using EventPilot.Application.Events.Commands.CreateEvent;
using EventPilot.Application.Events.Commands.DeleteEvent;
using EventPilot.Application.Events.Commands.UpdateEvent;
using EventPilot.Application.Events.Queries;
using EventPilot.Application.Registrations.Commands.CancelRegistration;
using EventPilot.Application.Registrations.Commands.CreateRegistration;
using EventPilot.Application.Registrations.Queries;
using EventPilot.Application.Registrations.Queries.ListEventRegistrations;
using EventPilot.Application.Workspaces;
using EventPilot.Domain.Entities;
using Xunit;

namespace EventPilot.Tests;

// Every handler that acts for "the current user" must refuse an untrusted identity
// before it touches a dependency. Dependencies are null, so any access fails the test.
[Trait("Category", "Unit")]
public sealed class HandlerAuthenticationGuardTests
{
    public static TheoryData<string> Handlers => new()
    {
        "CreateEvent", "UpdateEvent", "DeleteEvent", "ListWorkspaceEvents",
        "CreateRegistration", "CancelRegistration", "ListMyRegistrations", "ListEventRegistrations", "Logout",
        "CreateWorkspace", "RenameWorkspace", "DeleteWorkspace", "TransferOwnership", "ListMyWorkspaces", "GetWorkspace",
        "ListMembers", "ChangeMemberRole", "RemoveMember",
        "InviteMember", "ListInvitations", "RevokeInvitation", "ResendInvitation", "AcceptInvitation"
    };

    [Theory]
    [MemberData(nameof(Handlers))]
    public async Task Handler_rejects_untrusted_identity_before_touching_dependencies(string handler)
    {
        var untrusted = new[]
        {
            new TestCurrentUser { IsAuthenticated = false, UserId = 1 },
            new TestCurrentUser { UserId = null },
            new TestCurrentUser { UserId = 0 },
            new TestCurrentUser { UserId = -1 }
        };
        foreach (var user in untrusted)
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(handler, user));
    }

    private static Task Run(string handler, ICurrentUser user) => handler switch
    {
        "CreateEvent" => new CreateEventCommandHandler(user, null!, null!).Handle(new CreateEventCommand(Guid.NewGuid(), null!), default),
        "UpdateEvent" => new UpdateEventCommandHandler(null!, null!, user).Handle(new UpdateEventCommand(Guid.NewGuid(), Guid.NewGuid(), null!), default),
        "DeleteEvent" => new DeleteEventCommandHandler(null!, null!, user).Handle(new DeleteEventCommand(Guid.NewGuid(), Guid.NewGuid()), default),
        "ListWorkspaceEvents" => new ListWorkspaceEventsQueryHandler(null!, null!, user).Handle(new ListWorkspaceEventsQuery(Guid.NewGuid()), default),
        "CreateRegistration" => new CreateRegistrationHandler(null!, null!, user).Handle(new CreateRegistrationCommand(Guid.NewGuid()), default),
        "CancelRegistration" => new CancelRegistrationHandler(null!, user).Handle(new CancelRegistrationCommand(Guid.NewGuid()), default),
        "ListMyRegistrations" => new ListMyRegistrationsHandler(null!, user).Handle(new ListMyRegistrationsQuery(), default),
        "ListEventRegistrations" => new ListEventRegistrationsHandler(null!, null!, null!, user).Handle(new ListEventRegistrationsQuery(Guid.NewGuid(), Guid.NewGuid()), default),
        "Logout" => new LogoutHandler(null!, user).Handle(new LogoutCommand(), default),
        "CreateWorkspace" => new CreateWorkspaceHandler(null!, user).Handle(new CreateWorkspaceCommand("Team"), default),
        "RenameWorkspace" => new RenameWorkspaceHandler(null!, user).Handle(new RenameWorkspaceCommand(Guid.NewGuid(), "Team"), default),
        "DeleteWorkspace" => new DeleteWorkspaceHandler(null!, user).Handle(new DeleteWorkspaceCommand(Guid.NewGuid()), default),
        "TransferOwnership" => new TransferOwnershipHandler(null!, user).Handle(new TransferOwnershipCommand(Guid.NewGuid(), 2), default),
        "ListMyWorkspaces" => new ListMyWorkspacesHandler(null!, user).Handle(new ListMyWorkspacesQuery(), default),
        "GetWorkspace" => new GetWorkspaceHandler(null!, user).Handle(new GetWorkspaceQuery(Guid.NewGuid()), default),
        "ListMembers" => new ListMembersHandler(null!, user).Handle(new ListMembersQuery(Guid.NewGuid()), default),
        "ChangeMemberRole" => new ChangeMemberRoleHandler(null!, user).Handle(new ChangeMemberRoleCommand(Guid.NewGuid(), 2, WorkspaceRole.Viewer), default),
        "RemoveMember" => new RemoveMemberHandler(null!, user).Handle(new RemoveMemberCommand(Guid.NewGuid(), 2), default),
        "InviteMember" => new InviteMemberHandler(null!, user, null!).Handle(new InviteMemberCommand(Guid.NewGuid(), "a@example.com", WorkspaceRole.Viewer), default),
        "ListInvitations" => new ListInvitationsHandler(null!, user).Handle(new ListInvitationsQuery(Guid.NewGuid()), default),
        "RevokeInvitation" => new RevokeInvitationHandler(null!, user).Handle(new RevokeInvitationCommand(Guid.NewGuid(), Guid.NewGuid()), default),
        "ResendInvitation" => new ResendInvitationHandler(null!, user, null!).Handle(new ResendInvitationCommand(Guid.NewGuid(), Guid.NewGuid()), default),
        "AcceptInvitation" => new AcceptInvitationHandler(null!, user).Handle(new AcceptInvitationCommand("token"), default),
        _ => throw new ArgumentOutOfRangeException(nameof(handler), handler, null)
    };
}
