using EventPilot.Application.Common.Exceptions;
using EventPilot.Application.Registrations.Common.Exceptions;
using EventPilot.Application.Workspaces;
using EventPilot.Domain.Entities;
using Xunit;

namespace EventPilot.Tests;

// Pure workspace permission rules: no database, runs in milliseconds.
[Trait("Category", "Unit")]
public sealed class WorkspaceAccessTests
{
    [Fact]
    public void Non_members_get_not_found_so_the_workspace_stays_hidden()
    {
        foreach (var minimum in Enum.GetValues<WorkspaceRole>())
            Assert.Throws<NotFoundException>(() => WorkspaceAccess.Require(null, minimum));
    }

    [Theory]
    [InlineData(WorkspaceRole.Owner, WorkspaceRole.Owner, true)]
    [InlineData(WorkspaceRole.Admin, WorkspaceRole.Owner, false)]
    [InlineData(WorkspaceRole.Admin, WorkspaceRole.Admin, true)]
    [InlineData(WorkspaceRole.Organizer, WorkspaceRole.Admin, false)]
    [InlineData(WorkspaceRole.Organizer, WorkspaceRole.Organizer, true)]
    [InlineData(WorkspaceRole.Viewer, WorkspaceRole.Organizer, false)]
    [InlineData(WorkspaceRole.Viewer, WorkspaceRole.Viewer, true)]
    [InlineData(WorkspaceRole.Owner, WorkspaceRole.Viewer, true)]
    public void Higher_roles_include_the_permissions_of_lower_roles(WorkspaceRole caller, WorkspaceRole minimum, bool allowed)
    {
        if (allowed) Assert.Equal(caller, WorkspaceAccess.Require(caller, minimum));
        else Assert.Throws<ForbiddenException>(() => WorkspaceAccess.Require(caller, minimum));
    }

    [Fact]
    public void Only_viewers_cannot_manage_events_and_owner_is_never_assignable()
    {
        Assert.Equal([WorkspaceRole.Owner, WorkspaceRole.Admin, WorkspaceRole.Organizer],
            Enum.GetValues<WorkspaceRole>().Where(WorkspaceAccess.CanManageEvents));
        Assert.Equal([WorkspaceRole.Admin, WorkspaceRole.Organizer, WorkspaceRole.Viewer],
            Enum.GetValues<WorkspaceRole>().Where(WorkspaceAccess.IsAssignable));
        Assert.False(WorkspaceAccess.IsAssignable((WorkspaceRole)7));
    }

    [Theory]
    [InlineData(WorkspaceRole.Owner, WorkspaceRole.Admin, true)]
    [InlineData(WorkspaceRole.Admin, WorkspaceRole.Admin, true)]
    [InlineData(WorkspaceRole.Admin, WorkspaceRole.Viewer, true)]
    [InlineData(WorkspaceRole.Admin, WorkspaceRole.Owner, false)]
    [InlineData(WorkspaceRole.Organizer, WorkspaceRole.Viewer, false)]
    [InlineData(WorkspaceRole.Viewer, WorkspaceRole.Viewer, false)]
    public void Owners_and_admins_change_roles_except_the_owners(WorkspaceRole actor, WorkspaceRole target, bool allowed)
    {
        if (allowed) WorkspaceAccess.EnsureCanChangeRole(actor, target);
        else Assert.Throws<ForbiddenException>(() => WorkspaceAccess.EnsureCanChangeRole(actor, target));
    }

    [Fact]
    public void Any_member_but_the_owner_can_leave()
    {
        foreach (var role in new[] { WorkspaceRole.Admin, WorkspaceRole.Organizer, WorkspaceRole.Viewer })
            WorkspaceAccess.EnsureCanRemove(role, removingSelf: true, role);
        Assert.Throws<BusinessRuleException>(() =>
            WorkspaceAccess.EnsureCanRemove(WorkspaceRole.Owner, removingSelf: true, WorkspaceRole.Owner));
    }

    [Theory]
    [InlineData(WorkspaceRole.Owner, WorkspaceRole.Admin, true)]
    [InlineData(WorkspaceRole.Admin, WorkspaceRole.Organizer, true)]
    [InlineData(WorkspaceRole.Admin, WorkspaceRole.Owner, false)]
    [InlineData(WorkspaceRole.Organizer, WorkspaceRole.Viewer, false)]
    [InlineData(WorkspaceRole.Viewer, WorkspaceRole.Viewer, false)]
    public void Only_owners_and_admins_remove_others_and_never_the_owner(WorkspaceRole actor, WorkspaceRole target, bool allowed)
    {
        if (allowed) WorkspaceAccess.EnsureCanRemove(actor, removingSelf: false, target);
        else Assert.Throws<ForbiddenException>(() => WorkspaceAccess.EnsureCanRemove(actor, removingSelf: false, target));
    }

    [Fact]
    public void Invitation_tokens_are_random_url_safe_and_stored_only_as_hashes()
    {
        var (first, hash) = InvitationTokens.Create();
        var (second, _) = InvitationTokens.Create();
        Assert.NotEqual(first, second);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", first);
        Assert.Equal(32, hash.Length);
        Assert.Equal(hash, InvitationTokens.Hash(first));
        Assert.NotEqual(hash, InvitationTokens.Hash(second));
        Assert.Equal(TimeSpan.FromDays(7), InvitationTokens.Lifetime);
    }
}
