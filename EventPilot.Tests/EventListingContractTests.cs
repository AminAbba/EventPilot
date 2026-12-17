using System.Reflection;
using EventPilot.Application.Events.Queries;
using EventPilot.Application.Registrations.Queries;
using EventPilot.Application.Registrations.Queries.ListEventRegistrations;
using EventPilot.Web.Controllers;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace EventPilot.Tests;

[Trait("Category", "Unit")]
public sealed class EventListingContractTests
{
    [Theory]
    [InlineData(0, 20)]
    [InlineData(-1, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(int.MaxValue, 100)]
    public void Discovery_invalid_pagination_is_rejected_for_both_queries(int page, int size)
    {
        Assert.False(new ListEventQueryValidator().Validate(new ListEventQuery(page, size)).IsValid);
        Assert.False(new ListWorkspaceEventsQueryValidator().Validate(new ListWorkspaceEventsQuery(Guid.NewGuid(), page, size)).IsValid);
        Assert.False(new ListMyRegistrationsValidator().Validate(new ListMyRegistrationsQuery(page, size)).IsValid);
        Assert.False(new ListEventRegistrationsQueryValidator()
            .Validate(new ListEventRegistrationsQuery(Guid.NewGuid(), Guid.NewGuid(), page, size)).IsValid);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 100)]
    [InlineData(21474837, 100)]
    public void Pagination_accepts_valid_boundaries_for_all_lists(int page, int size)
    {
        Assert.True(new ListEventQueryValidator().Validate(new ListEventQuery(page, size)).IsValid);
        Assert.True(new ListWorkspaceEventsQueryValidator().Validate(new ListWorkspaceEventsQuery(Guid.NewGuid(), page, size)).IsValid);
        Assert.True(new ListMyRegistrationsValidator().Validate(new ListMyRegistrationsQuery(page, size)).IsValid);
        Assert.True(new ListEventRegistrationsQueryValidator()
            .Validate(new ListEventRegistrationsQuery(Guid.NewGuid(), Guid.NewGuid(), page, size)).IsValid);
    }

    [Fact]
    public void Discovery_valid_defaults_and_invalid_filters()
    {
        Assert.True(new ListEventQueryValidator().Validate(new ListEventQuery()).IsValid);
        Assert.True(new ListWorkspaceEventsQueryValidator().Validate(new ListWorkspaceEventsQuery(Guid.NewGuid())).IsValid);
        Assert.False(new ListWorkspaceEventsQueryValidator().Validate(new ListWorkspaceEventsQuery(Guid.Empty)).IsValid);
        Assert.False(new ListEventQueryValidator().Validate(new ListEventQuery(Price: -1)).IsValid);
        Assert.False(new ListEventQueryValidator().Validate(new ListEventQuery(Search: new string('a', 101))).IsValid);
    }

    [Fact]
    public void Only_public_discovery_and_details_bypass_controller_authorization()
    {
        var controller = typeof(EventsController);
        Assert.NotNull(controller.GetCustomAttribute<AuthorizeAttribute>());
        foreach (var method in new[] { nameof(EventsController.List), nameof(EventsController.GetById) })
            Assert.NotNull(controller.GetMethod(method)!.GetCustomAttribute<AllowAnonymousAttribute>());
        // Event management, workspaces and invitations always require a signed-in caller.
        foreach (var type in new[] { typeof(WorkspaceEventsController), typeof(WorkspacesController), typeof(InvitationsController) })
        {
            Assert.NotNull(type.GetCustomAttribute<AuthorizeAttribute>());
            Assert.All(type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
                method => Assert.Null(method.GetCustomAttribute<AllowAnonymousAttribute>()));
        }
    }

}

