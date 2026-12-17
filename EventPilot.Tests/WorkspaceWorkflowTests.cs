using System.Net;
using System.Net.Http.Json;
using EventPilot.Application.Abstractions.Models;
using EventPilot.Application.Common.Models;
using EventPilot.Application.Events.Dtos;
using EventPilot.Application.Registrations.Dtos;
using EventPilot.Application.Workspaces;
using EventPilot.Domain.Entities;
using EventPilot.Domain.Enums;
using EventPilot.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace EventPilot.Tests;

// Multi-tenant workspaces: membership, the Owner/Admin/Organizer/Viewer roles, invitations,
// ownership transfer, deletion, and the migration that moved existing organizers into workspaces.
public sealed partial class SqlIntegrationTests
{
    private static string Members(Guid workspaceId) => $"/api/workspaces/{workspaceId}/members";
    private static string Invitations(Guid workspaceId) => $"/api/workspaces/{workspaceId}/invitations";
    private static string WorkspaceEvents(Guid workspaceId) => $"/api/workspaces/{workspaceId}/events";

    private static async Task<T> Data<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.Equal(expected, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ApiResult<T>>())!.Data!;
    }

    private static string InvitationToken(CapturedMail mail)
    {
        // Invitation links point at the React app's accept route, not at the API host.
        var link = mail.Messages.Last().Split('\n').Single(x => x.StartsWith("https://"));
        var uri = new Uri(link);
        Assert.Equal(TestFrontendBaseUrl + "invitations/accept", uri.GetLeftPart(UriPartial.Path));
        return QueryHelpers.ParseQuery(uri.Query)["token"].ToString();
    }

    [Fact]
    public async Task Creating_a_workspace_makes_the_caller_its_owner_and_hides_it_from_outsiders()
    {
        await using var api = Api();
        using var creator = Client(api, 3);
        using var outsider = Client(api, 4);
        await AssertError(await creator.PostAsJsonAsync("/api/workspaces", new { name = "   " }), HttpStatusCode.BadRequest);
        await AssertError(await creator.PostAsJsonAsync("/api/workspaces", new { name = new string('a', 101) }), HttpStatusCode.BadRequest);

        var id = await Data<Guid>(await creator.PostAsJsonAsync("/api/workspaces", new { name = "  Training team  " }), HttpStatusCode.Created);

        var mine = Assert.Single(await Data<List<WorkspaceDto>>(await creator.GetAsync("/api/workspaces")));
        Assert.Equal((id, "Training team", WorkspaceRole.Owner, 1), (mine.Id, mine.Name, mine.MyRole, mine.MemberCount));
        Assert.Equal(mine, await Data<WorkspaceDto>(await creator.GetAsync($"/api/workspaces/{id}")));
        Assert.Empty(await Data<List<WorkspaceDto>>(await outsider.GetAsync("/api/workspaces")));
        foreach (var url in new[] { $"/api/workspaces/{id}", Members(id), WorkspaceEvents(id), $"/api/workspaces/{Guid.NewGuid()}" })
            await AssertError(await outsider.GetAsync(url), HttpStatusCode.NotFound);
        await AssertError(await outsider.PatchAsJsonAsync($"/api/workspaces/{id}", new { name = "Taken" }), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.OK, (await creator.PatchAsJsonAsync($"/api/workspaces/{id}", new { name = "Renamed" })).StatusCode);
        Assert.Equal("Renamed", (await Data<WorkspaceDto>(await creator.GetAsync($"/api/workspaces/{id}"))).Name);
        await using var db = new EventPilotDbContext(options);
        Assert.Equal(WorkspaceRole.Owner, (await db.WorkspaceMembers.SingleAsync(x => x.WorkspaceId == id)).Role);
    }

    [Fact]
    public async Task Each_role_gets_exactly_its_permissions_on_workspace_events()
    {
        await AddMember(Workspace1, 3, WorkspaceRole.Admin);
        await AddMember(Workspace1, 4, WorkspaceRole.Organizer);
        await AddMember(Workspace1, 5, WorkspaceRole.Viewer);
        var ownersEvent = await Event(2);
        await Register(ownersEvent, 6);
        await using var api = Api();
        using var admin = Client(api, 3);
        using var organizer = Client(api, 4);
        using var viewer = Client(api, 5);

        // Organizers create events and edit any event of the workspace, not only their own.
        var created = await Data<Guid>(await organizer.PostAsJsonAsync(WorkspaceEvents(Workspace1), ValidNewEvent("Organizer's")), HttpStatusCode.Created);
        var update = UpdatedEvent();
        update.RowVersion = (await Data<EventDto>(await organizer.GetAsync($"/api/events/{ownersEvent}"))).RowVersion;
        Assert.Equal(HttpStatusCode.OK, (await organizer.PutAsJsonAsync(EventUrl(Workspace1, ownersEvent), update)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync(EventUrl(Workspace1, created))).StatusCode);

        // Viewers read everything, drafts and attendee lists included, but change nothing.
        var draft = await Data<Guid>(await admin.PostAsJsonAsync(WorkspaceEvents(Workspace1), new CreateEventDto
        {
            Title = "Draft", Description = "Draft", Location = "Paris", Capacity = 3, Status = EventStatus.Draft,
            StartAt = DateTime.UtcNow.AddDays(3), EndAt = DateTime.UtcNow.AddDays(4)
        }), HttpStatusCode.Created);
        var listing = await Data<PagedResult<EventDto>>(await viewer.GetAsync(WorkspaceEvents(Workspace1)));
        Assert.Equal(new[] { ownersEvent, draft }.Order(), listing.Items.Select(x => x.Id).Order());
        Assert.All(listing.Items, x => Assert.Equal(Workspace1, x.WorkspaceId));
        Assert.Equal(EventStatus.Draft, (await Data<EventDto>(await viewer.GetAsync($"/api/events/{draft}"))).Status);
        var attendees = await Data<PagedResult<ListEventRegistrationsDto>>(await viewer.GetAsync(EventUrl(Workspace1, ownersEvent) + "/registrations"));
        Assert.Equal("user6@example.com", Assert.Single(attendees.Items).Email);
        await AssertError(await viewer.PostAsJsonAsync(WorkspaceEvents(Workspace1), ValidNewEvent()), HttpStatusCode.Forbidden);
        await AssertError(await viewer.PutAsJsonAsync(EventUrl(Workspace1, draft), update), HttpStatusCode.Forbidden);
        await AssertError(await viewer.DeleteAsync(EventUrl(Workspace1, draft)), HttpStatusCode.Forbidden);
        // Drafts stay hidden from everyone outside the workspace.
        using var outsider = Client(api, 2);
        await AssertError(await outsider.GetAsync($"/api/events/{draft}"), HttpStatusCode.NotFound);
        await using var db = new EventPilotDbContext(options);
        var ev = await db.Events.SingleAsync(x => x.Id == draft);
        Assert.Equal((Workspace1, 3), (ev.WorkspaceId, ev.OrganizerUserId)); // Created by the Admin, owned by the workspace.
    }

    [Fact]
    public async Task Only_owners_and_admins_manage_members_and_the_owner_is_protected()
    {
        await AddMember(Workspace1, 3, WorkspaceRole.Admin);
        await AddMember(Workspace1, 4, WorkspaceRole.Organizer);
        await AddMember(Workspace1, 5, WorkspaceRole.Viewer);
        await AddMember(Workspace1, 6, WorkspaceRole.Viewer);
        await using var api = Api();
        using var owner = Client(api, 1);
        using var admin = Client(api, 3);
        using var organizer = Client(api, 4);
        using var viewer = Client(api, 5);

        var members = await Data<PagedResult<WorkspaceMemberDto>>(await viewer.GetAsync(Members(Workspace1)));
        Assert.Equal([1, 3, 4, 5, 6], members.Items.Select(x => x.UserId));
        Assert.Equal(WorkspaceRole.Owner, members.Items[0].Role);
        await AssertError(await viewer.GetAsync(Members(Workspace1) + "?pageSize=101"), HttpStatusCode.BadRequest);

        // A promotion applies on the next request with the same token: membership is not in the JWT.
        await AssertError(await organizer.PatchAsJsonAsync(Members(Workspace1) + "/5", new { role = WorkspaceRole.Admin }), HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync(Members(Workspace1) + "/5", new { role = WorkspaceRole.Organizer })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await viewer.PostAsJsonAsync(WorkspaceEvents(Workspace1), ValidNewEvent())).StatusCode);
        await AssertError(await admin.PatchAsJsonAsync(Members(Workspace1) + "/1", new { role = WorkspaceRole.Viewer }), HttpStatusCode.Forbidden);
        await AssertError(await owner.PatchAsJsonAsync(Members(Workspace1) + "/3", new { role = WorkspaceRole.Owner }), HttpStatusCode.BadRequest);
        await AssertError(await owner.PatchAsJsonAsync(Members(Workspace1) + "/12", new { role = WorkspaceRole.Viewer }), HttpStatusCode.NotFound);

        await AssertError(await viewer.DeleteAsync(Members(Workspace1) + "/6"), HttpStatusCode.Forbidden);
        await AssertError(await admin.DeleteAsync(Members(Workspace1) + "/1"), HttpStatusCode.Forbidden);
        await AssertError(await owner.DeleteAsync(Members(Workspace1) + "/1"), HttpStatusCode.Conflict);
        // An Organizer cannot probe who else is a member.
        await AssertError(await organizer.DeleteAsync(Members(Workspace1) + "/12"), HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync(Members(Workspace1) + "/6")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await organizer.DeleteAsync(Members(Workspace1) + "/4")).StatusCode); // Leaving.
        await AssertError(await organizer.GetAsync(WorkspaceEvents(Workspace1)), HttpStatusCode.NotFound);

        await using var db = new EventPilotDbContext(options);
        Assert.Equal(new[] { (1, WorkspaceRole.Owner), (3, WorkspaceRole.Admin), (5, WorkspaceRole.Organizer) },
            await db.WorkspaceMembers.Where(x => x.WorkspaceId == Workspace1).OrderBy(x => x.UserId)
                .Select(x => ValueTuple.Create(x.UserId, x.Role)).ToListAsync());
    }

    [Fact]
    public async Task Invitation_is_emailed_accepted_once_by_the_invited_address_and_grants_its_role()
    {
        var mail = new CapturedMail();
        await using var api = AccountApi(mail);
        using var owner = Client(api, 1);
        await AssertError(await owner.PostAsJsonAsync(Invitations(Workspace1), new { email = "not-an-email", role = WorkspaceRole.Viewer }), HttpStatusCode.BadRequest);
        await AssertError(await owner.PostAsJsonAsync(Invitations(Workspace1), new { email = "x@example.com", role = WorkspaceRole.Owner }), HttpStatusCode.BadRequest);

        var sent = await Data<InvitationSentResult>(await owner.PostAsJsonAsync(Invitations(Workspace1),
            new { email = "Account@Example.com", role = WorkspaceRole.Organizer }), HttpStatusCode.Created);
        Assert.True(sent.EmailSent);
        Assert.Equal(("Account@Example.com", WorkspaceRole.Organizer, "Workspace 1"), (sent.Invitation.Email, sent.Invitation.Role, sent.Invitation.WorkspaceName));
        Assert.InRange(sent.Invitation.ExpiresAt, DateTime.UtcNow.AddDays(7).AddMinutes(-1), DateTime.UtcNow.AddDays(7));
        var token = InvitationToken(mail);
        Assert.Equal(sent.Invitation.Id, Assert.Single(await Data<List<WorkspaceInvitationDto>>(await owner.GetAsync(Invitations(Workspace1)))).Id);

        // The invitee signs up first, with the invited address.
        using var invitee = Client(api);
        await AssertError(await invitee.PostAsJsonAsync("/api/invitations/accept", new { token }), HttpStatusCode.Unauthorized);
        await RegisterAccount(invitee);
        Authorize(invitee, (await LoginAccount(invitee)).AccessToken!);
        using var someoneElse = Client(api, 3);
        await AssertError(await someoneElse.PostAsJsonAsync("/api/invitations/accept", new { token }), HttpStatusCode.Forbidden);
        await AssertError(await invitee.PostAsJsonAsync("/api/invitations/accept", new { token = token + "x" }), HttpStatusCode.BadRequest);

        var accepted = await Data<AcceptedInvitation>(await invitee.PostAsJsonAsync("/api/invitations/accept", new { token }));

        Assert.Equal(new AcceptedInvitation(Workspace1, "Workspace 1", WorkspaceRole.Organizer), accepted);
        Assert.Equal(WorkspaceRole.Organizer, Assert.Single(await Data<List<WorkspaceDto>>(await invitee.GetAsync("/api/workspaces"))).MyRole);
        Assert.Equal(HttpStatusCode.Created, (await invitee.PostAsJsonAsync(WorkspaceEvents(Workspace1), ValidNewEvent())).StatusCode);
        await AssertError(await invitee.PostAsJsonAsync("/api/invitations/accept", new { token }), HttpStatusCode.BadRequest);
        Assert.Empty(await Data<List<WorkspaceInvitationDto>>(await owner.GetAsync(Invitations(Workspace1))));
        // Members are not invited again.
        await AssertError(await owner.PostAsJsonAsync(Invitations(Workspace1), new { email = "account@example.com", role = WorkspaceRole.Viewer }), HttpStatusCode.Conflict);
        await using var db = new EventPilotDbContext(options);
        var stored = await db.WorkspaceInvitations.SingleAsync();
        Assert.Equal(InvitationTokens.Hash(token), stored.TokenHash); // Only the hash is stored.
        Assert.NotNull(stored.AcceptedAt);
    }

    [Fact]
    public async Task Revoked_resent_and_expired_invitations_stop_working()
    {
        var mail = new CapturedMail();
        await using var api = AccountApi(mail);
        await AddMember(Workspace1, 3, WorkspaceRole.Admin);
        await AddMember(Workspace1, 4, WorkspaceRole.Organizer);
        using var admin = Client(api, 3);
        using var organizer = Client(api, 4);
        using var invitee = Client(api, 5); // user5@example.com
        await AssertError(await organizer.PostAsJsonAsync(Invitations(Workspace1), new { email = "user5@example.com", role = WorkspaceRole.Viewer }), HttpStatusCode.Forbidden);
        await AssertError(await organizer.GetAsync(Invitations(Workspace1)), HttpStatusCode.Forbidden);

        var first = await Data<InvitationSentResult>(await admin.PostAsJsonAsync(Invitations(Workspace1), new { email = "user5@example.com", role = WorkspaceRole.Viewer }), HttpStatusCode.Created);
        var revokedToken = InvitationToken(mail);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync($"{Invitations(Workspace1)}/{first.Invitation.Id}")).StatusCode);
        await AssertError(await admin.DeleteAsync($"{Invitations(Workspace1)}/{first.Invitation.Id}"), HttpStatusCode.NotFound);
        await AssertError(await invitee.PostAsJsonAsync("/api/invitations/accept", new { token = revokedToken }), HttpStatusCode.BadRequest);

        // A new invitation replaces a pending one for the same address; resending replaces its link.
        var second = await Data<InvitationSentResult>(await admin.PostAsJsonAsync(Invitations(Workspace1), new { email = "user5@example.com", role = WorkspaceRole.Viewer }), HttpStatusCode.Created);
        var replacedToken = InvitationToken(mail);
        var third = await Data<InvitationSentResult>(await admin.PostAsJsonAsync(Invitations(Workspace1), new { email = "USER5@example.com", role = WorkspaceRole.Admin }), HttpStatusCode.Created);
        Assert.Equal(third.Invitation.Id, Assert.Single(await Data<List<WorkspaceInvitationDto>>(await admin.GetAsync(Invitations(Workspace1)))).Id);
        await AssertError(await invitee.PostAsJsonAsync("/api/invitations/accept", new { token = replacedToken }), HttpStatusCode.BadRequest);
        var thirdToken = InvitationToken(mail);
        await AssertError(await admin.PostAsync($"{Invitations(Workspace1)}/{second.Invitation.Id}/resend", null), HttpStatusCode.NotFound);

        // Expired: the link no longer works, but resending issues a new one with a fresh expiry.
        await using (var db = new EventPilotDbContext(options))
            await db.WorkspaceInvitations.Where(x => x.Id == third.Invitation.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, DateTime.UtcNow.AddMinutes(-1)));
        Assert.True(Assert.Single(await Data<List<WorkspaceInvitationDto>>(await admin.GetAsync(Invitations(Workspace1)))).IsExpired);
        await AssertError(await invitee.PostAsJsonAsync("/api/invitations/accept", new { token = thirdToken }), HttpStatusCode.BadRequest);
        var resent = await Data<InvitationSentResult>(await admin.PostAsync($"{Invitations(Workspace1)}/{third.Invitation.Id}/resend", null));
        Assert.False(resent.Invitation.IsExpired);
        var resentToken = InvitationToken(mail);
        Assert.NotEqual(thirdToken, resentToken);
        await AssertError(await invitee.PostAsJsonAsync("/api/invitations/accept", new { token = thirdToken }), HttpStatusCode.BadRequest);
        Assert.Equal(WorkspaceRole.Admin, (await Data<AcceptedInvitation>(await invitee.PostAsJsonAsync("/api/invitations/accept", new { token = resentToken }))).Role);
    }

    [Fact]
    public async Task Undeliverable_invitation_is_still_created_and_reported()
    {
        var mail = new CapturedMail { Fail = true };
        await using var api = AccountApi(mail);
        using var owner = Client(api, 1);
        var response = await owner.PostAsJsonAsync(Invitations(Workspace1), new { email = "user5@example.com", role = WorkspaceRole.Viewer });
        var sent = await Data<InvitationSentResult>(response, HttpStatusCode.Created);
        Assert.False(sent.EmailSent);
        Assert.Single(await Data<List<WorkspaceInvitationDto>>(await owner.GetAsync(Invitations(Workspace1))));
    }

    [Fact]
    public async Task Concurrent_acceptances_of_one_invitation_add_exactly_one_membership()
    {
        var mail = new CapturedMail();
        await using var api = AccountApi(mail);
        using var owner = Client(api, 1);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync(Invitations(Workspace1), new { email = "user5@example.com", role = WorkspaceRole.Viewer })).StatusCode);
        var token = InvitationToken(mail);
        using var invitee = Client(api, 5);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => invitee.PostAsJsonAsync("/api/invitations/accept", new { token })));

        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
        Assert.All(responses, x => Assert.Contains(x.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.Conflict }));
        await using var db = new EventPilotDbContext(options);
        Assert.Equal(1, await db.WorkspaceMembers.CountAsync(x => x.WorkspaceId == Workspace1 && x.UserId == 5));
    }

    [Fact]
    public async Task Ownership_transfer_promotes_a_member_and_demotes_the_previous_owner_to_admin()
    {
        await AddMember(Workspace1, 3, WorkspaceRole.Viewer);
        await using var api = Api();
        using var owner = Client(api, 1);
        using var member = Client(api, 3);
        await AssertError(await member.PostAsJsonAsync($"/api/workspaces/{Workspace1}/ownership", new { userId = 3 }), HttpStatusCode.Forbidden);
        await AssertError(await owner.PostAsJsonAsync($"/api/workspaces/{Workspace1}/ownership", new { userId = 4 }), HttpStatusCode.NotFound);
        await AssertError(await owner.PostAsJsonAsync($"/api/workspaces/{Workspace1}/ownership", new { userId = 1 }), HttpStatusCode.BadRequest);

        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync($"/api/workspaces/{Workspace1}/ownership", new { userId = 3 })).StatusCode);

        Assert.Equal(WorkspaceRole.Admin, (await Data<WorkspaceDto>(await owner.GetAsync($"/api/workspaces/{Workspace1}"))).MyRole);
        Assert.Equal(WorkspaceRole.Owner, (await Data<WorkspaceDto>(await member.GetAsync($"/api/workspaces/{Workspace1}"))).MyRole);
        await AssertError(await owner.DeleteAsync($"/api/workspaces/{Workspace1}"), HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.OK, (await owner.DeleteAsync(Members(Workspace1) + "/1")).StatusCode); // Former Owner can leave now.
        // The database itself refuses a second Owner.
        await using var db = new EventPilotDbContext(options);
        db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = Workspace1, UserId = 4, Role = WorkspaceRole.Owner });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Deleting_a_workspace_cancels_its_unended_events_and_locks_out_members_and_invitees()
    {
        var mail = new CapturedMail();
        await using var api = AccountApi(mail);
        await AddMember(Workspace1, 3, WorkspaceRole.Admin);
        var upcoming = await Event(3);
        await Register(upcoming, 5);
        var ended = await AddEvent(Workspace1, 1, TimeSpan.FromDays(-3), TimeSpan.FromHours(2), capacity: 3);
        await AddConfirmedRegistration(ended, 6);
        var otherWorkspace = await AddEvent(Workspace2, 2, TimeSpan.FromDays(1), TimeSpan.FromHours(2));
        using var owner = Client(api, 1);
        using var admin = Client(api, 3);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync(Invitations(Workspace1), new { email = "user7@example.com", role = WorkspaceRole.Viewer })).StatusCode);
        var token = InvitationToken(mail);
        await AssertError(await admin.DeleteAsync($"/api/workspaces/{Workspace1}"), HttpStatusCode.Forbidden);

        var result = await Data<WorkspaceDeletionResult>(await owner.DeleteAsync($"/api/workspaces/{Workspace1}"));

        Assert.Equal(1, result.EventsCancelled);
        foreach (var client in new[] { owner, admin })
        {
            await AssertError(await client.GetAsync($"/api/workspaces/{Workspace1}"), HttpStatusCode.NotFound);
            await AssertError(await client.PostAsJsonAsync(WorkspaceEvents(Workspace1), ValidNewEvent()), HttpStatusCode.NotFound);
            Assert.Empty(await Data<List<WorkspaceDto>>(await client.GetAsync("/api/workspaces")));
        }
        await AssertError(await owner.DeleteAsync($"/api/workspaces/{Workspace1}"), HttpStatusCode.NotFound);
        using var invitee = Client(api, 7);
        await AssertError(await invitee.PostAsJsonAsync("/api/invitations/accept", new { token }), HttpStatusCode.BadRequest);
        using var anonymous = Client(api);
        var listing = await anonymous.GetStringAsync("/api/events");
        Assert.DoesNotContain(upcoming.ToString(), listing);
        Assert.Contains(otherWorkspace.ToString(), listing);
        Assert.Equal(RegistrationStatus.Cancelled, await RegistrationStatusOf(upcoming, 5));
        Assert.Equal(RegistrationStatus.Confirmed, await RegistrationStatusOf(ended, 6)); // History stays.
        await using var db = new EventPilotDbContext(options);
        Assert.Equal(EventStatus.Published, (await db.Events.SingleAsync(x => x.Id == ended)).Status);
        Assert.True((await db.Workspaces.SingleAsync(x => x.Id == Workspace1)).IsDeleted);
    }

    [Fact]
    public async Task Workspace_migration_moves_each_organizer_and_their_events_into_a_personal_workspace()
    {
        await using var current = new EventPilotDbContext(options);
        var connection = new SqlConnectionStringBuilder(current.Database.GetConnectionString()) { InitialCatalog = databaseName + "_workspaces" };
        var legacyOptions = new DbContextOptionsBuilder<EventPilotDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new EventPilotDbContext(legacyOptions);
        try
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261027181431_addingUserSoftDeletion");
            var organizer = await InsertLegacyUserAsync(db, "organizer", "Camille", "One");
            var deletedOrganizer = await InsertLegacyUserAsync(db, "gone", "Gone", "Two");
            var attendee = await InsertLegacyUserAsync(db, "attendee", "Attendee", "Three");
            await db.Database.ExecuteSqlAsync($"UPDATE AspNetUsers SET IsDeleted = 1, DeletedAt = SYSUTCDATETIME() WHERE Id = {deletedOrganizer}");
            await db.Database.ExecuteSqlAsync($"""
                DECLARE @Organizer int = (SELECT Id FROM AspNetRoles WHERE NormalizedName = N'ORGANIZER');
                DECLARE @User int = (SELECT Id FROM AspNetRoles WHERE NormalizedName = N'USER');
                INSERT INTO AspNetUserRoles (UserId, RoleId) VALUES ({organizer}, @Organizer), ({organizer}, @User),
                    ({deletedOrganizer}, @Organizer), ({attendee}, @User);
                """);
            var upcoming = await InsertLegacyEventAsync(db, organizer, daysFromNow: 5);
            var deletedEvent = await InsertLegacyEventAsync(db, organizer, isDeleted: true);
            var orphaned = await InsertLegacyEventAsync(db, deletedOrganizer);

            await migrator.MigrateAsync(); db.ChangeTracker.Clear();

            var memberships = await db.WorkspaceMembers.Include(x => x.Workspace).ToListAsync();
            Assert.Equal(2, memberships.Count);
            Assert.All(memberships, x => Assert.Equal(WorkspaceRole.Owner, x.Role));
            var personal = Assert.Single(memberships, x => x.UserId == organizer).Workspace;
            Assert.Equal(("Camille's workspace", false), (personal.Name, personal.IsDeleted));
            Assert.True(Assert.Single(memberships, x => x.UserId == deletedOrganizer).Workspace.IsDeleted);
            var events = await db.Events.IgnoreQueryFilters().ToDictionaryAsync(x => x.Id, x => x.WorkspaceId);
            Assert.Equal(personal.Id, events[upcoming]);
            Assert.Equal(personal.Id, events[deletedEvent]);
            Assert.NotEqual(personal.Id, events[orphaned]);
            // The global Organizer role is retired; affected accounts must log in again.
            Assert.False(await db.Roles.AnyAsync(x => x.NormalizedName == "ORGANIZER"));
            Assert.Equal(new[] { attendee, organizer }.Order(), await db.UserRoles.Select(x => x.UserId).OrderBy(x => x).ToListAsync());
            Assert.NotEqual("before", await SecurityStampAsync(db, organizer));
            Assert.Equal("before", await SecurityStampAsync(db, attendee));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            Assert.Equal(databaseName + "_workspaces", db.Database.GetDbConnection().Database);
            await db.Database.EnsureDeletedAsync();
        }
    }
}
