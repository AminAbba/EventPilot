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
using EventPilot.Application.Users.Commands.BecomeOrganizer;
using Xunit;

namespace EventPilot.Tests;

// Every handler that acts for "the current user" must refuse an untrusted identity
// before it touches a dependency. Dependencies are null, so any access fails the test.
[Trait("Category", "Unit")]
public sealed class HandlerAuthenticationGuardTests
{
    public static TheoryData<string> Handlers => new()
    {
        "CreateEvent", "UpdateEvent", "DeleteEvent", "ListMyEvents",
        "CreateRegistration", "CancelRegistration", "ListMyRegistrations", "ListEventRegistrations",
        "BecomeOrganizer", "Logout"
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
        "CreateEvent" => new CreateEventCommandHandler(user, null!).Handle(new CreateEventCommand(null!), default),
        "UpdateEvent" => new UpdateEventCommandHandler(null!, user).Handle(new UpdateEventCommand(null!, Guid.NewGuid()), default),
        "DeleteEvent" => new DeleteEventCommandHandler(null!, user).Handle(new DeleteEventCommand(Guid.NewGuid()), default),
        "ListMyEvents" => new ListMyEventsQueryHandler(null!, user).Handle(new ListMyEventsQuery(), default),
        "CreateRegistration" => new CreateRegistrationHandler(null!, null!, user).Handle(new CreateRegistrationCommand(Guid.NewGuid()), default),
        "CancelRegistration" => new CancelRegistrationHandler(null!, user).Handle(new CancelRegistrationCommand(Guid.NewGuid()), default),
        "ListMyRegistrations" => new ListMyRegistrationsHandler(null!, user).Handle(new ListMyRegistrationsQuery(), default),
        "ListEventRegistrations" => new ListEventRegistrationsHandler(null!, null!, user).Handle(new ListEventRegistrationsQuery(Guid.NewGuid()), default),
        "BecomeOrganizer" => new BecomeOrganizerHandler(null!, user).Handle(new BecomeOrganizerCommand(), default),
        "Logout" => new LogoutHandler(null!, user).Handle(new LogoutCommand(), default),
        _ => throw new ArgumentOutOfRangeException(nameof(handler), handler, null)
    };
}
