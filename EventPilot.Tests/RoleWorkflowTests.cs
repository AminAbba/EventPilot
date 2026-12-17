using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Common.Models;
using EventPilot.Application.Events.Dtos;
using EventPilot.Application.Users.Dtos;
using EventPilot.Application.Workspaces;
using EventPilot.Domain.Entities;
using EventPilot.Infrastructure.Identity;
using EventPilot.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EventPilot.Tests;

public sealed partial class SqlIntegrationTests
{
    [Theory]
    [InlineData("/api/auth/register")]
    [InlineData("/api/users")]
    public async Task Signup_assigns_only_user_role_regardless_of_client_role_fields(string endpoint)
    {
        await using var api = AccountApi(new CapturedMail());
        using var client = Client(api);
        var response = await client.PostAsJsonAsync(endpoint, new
        {
            email = "account@example.com", password = "StrongPassword1!", firstName = "First", lastName = "Last",
            role = "Admin", roles = new[] { "Organizer", "Admin" }, isOrganizer = true
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Authorize(client, (await LoginAccount(client)).AccessToken!);
        var me = (await client.GetFromJsonAsync<ApiResult<MeDto>>("/api/users/me"))!.Data!;
        Assert.Equal([AppRoles.User], me.Roles);
        // Signup grants no management rights anywhere: workspaces are reached only by membership.
        await AssertError(await client.GetAsync($"/api/workspaces/{Workspace1}/events"), HttpStatusCode.NotFound);
        Assert.Empty((await client.GetFromJsonAsync<ApiResult<List<WorkspaceDto>>>("/api/workspaces"))!.Data!);
    }

    [Fact]
    public async Task Non_members_cannot_manage_events_but_can_register_and_cancel()
    {
        var id = await Event(2);
        await using var api = Api();
        using var attendee = Client(api, 3);
        using var anonymous = Client(api);
        var events = $"/api/workspaces/{Workspace1}/events";
        await AssertError(await anonymous.GetAsync(events), HttpStatusCode.Unauthorized);
        var update = UpdatedEvent(); update.RowVersion = [1, 2, 3, 4, 5, 6, 7, 8];
        await AssertError(await attendee.PostAsJsonAsync(events, ValidNewEvent()), HttpStatusCode.NotFound);
        await AssertError(await attendee.PutAsJsonAsync($"{events}/{id}", update), HttpStatusCode.NotFound);
        await AssertError(await attendee.DeleteAsync($"{events}/{id}"), HttpStatusCode.NotFound);
        await AssertError(await attendee.GetAsync(events), HttpStatusCode.NotFound);
        await AssertError(await attendee.GetAsync($"{events}/{id}/registrations"), HttpStatusCode.NotFound);
        // The retired self-service Organizer enrollment is gone.
        await AssertError(await attendee.PostAsync("/api/users/me/organizer", null), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/events")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await attendee.PostAsync($"/api/events/{id}/registrations", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await attendee.GetAsync("/api/users/me/registrations")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await attendee.DeleteAsync($"/api/events/{id}/registrations/me")).StatusCode);
    }

    [Fact]
    public async Task Removing_an_identity_role_immediately_rejects_stale_jwt_claims()
    {
        await using var api = Api();
        using var client = Client(api, 1);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/workspaces/{Workspace1}/events")).StatusCode);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync("1"))!;
            var stamp = user.SecurityStamp;
            Assert.True((await users.RemoveFromRoleAsync(user, AppRoles.User)).Succeeded);
            Assert.Equal(stamp, user.SecurityStamp); // The security stamp is unchanged.
        }
        await AssertError(await client.GetAsync($"/api/workspaces/{Workspace1}/events"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Signup_rolls_back_account_if_default_role_assignment_fails()
    {
        await using (var db = new EventPilotDbContext(options))
        {
            var role = await db.Roles.SingleAsync(x => x.NormalizedName == "USER");
            await db.UserRoles.Where(x => x.RoleId == role.Id).ExecuteDeleteAsync();
            db.Roles.Remove(role); await db.SaveChangesAsync();
        }
        await using var api = AccountApi(new CapturedMail());
        using var client = Client(api);
        await AssertError(await client.PostAsJsonAsync("/api/auth/register", new
        {
            email = "rollback@example.com", password = "StrongPassword1!", firstName = "Test", lastName = "User"
        }), HttpStatusCode.InternalServerError);
        await using var verify = new EventPilotDbContext(options);
        Assert.False(await verify.Users.AnyAsync(x => x.Email == "rollback@example.com"));
    }

    [Fact]
    public async Task Role_migration_preserves_existing_roles_and_grants_organizer_to_legacy_owners()
    {
        await using var current = new EventPilotDbContext(options);
        var connection = new SqlConnectionStringBuilder(current.Database.GetConnectionString()) { InitialCatalog = databaseName + "_roles" };
        var legacyOptions = new DbContextOptionsBuilder<EventPilotDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new EventPilotDbContext(legacyOptions);
        try
        {
            await db.GetService<IMigrator>().MigrateAsync("20260920144743_HardenMvpIntegrity");
            var existingRole = new IdentityRole<int> { Name = "ExistingRole", NormalizedName = "EXISTINGROLE" };
            db.Roles.Add(existingRole);
            await db.SaveChangesAsync();
            // Legacy users are inserted with SQL that matches the old schema: the current ApplicationUser
            // model has soft-deletion columns that do not exist until a later migration.
            var owner = new ApplicationUser { Id = await InsertLegacyUserAsync(db, "owner", "Owner", "One") };
            var attendee = new ApplicationUser { Id = await InsertLegacyUserAsync(db, "attendee", "User", "Two") };
            db.UserRoles.Add(new IdentityUserRole<int> { UserId = attendee.Id, RoleId = existingRole.Id });
            await InsertLegacyEventAsync(db, owner.Id, isDeleted: true);
            await db.SaveChangesAsync();
            // This test covers the role migration itself; AddWorkspaces, which later retires the Organizer
            // role, has its own migration test.
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(RolesMigration); db.ChangeTracker.Clear();
            var userRole = await db.Roles.SingleAsync(x => x.NormalizedName == "USER");
            var organizerRole = await db.Roles.SingleAsync(x => x.NormalizedName == "ORGANIZER");
            Assert.NotEqual(existingRole.Id, userRole.Id);
            Assert.Equal(2, await db.UserRoles.CountAsync(x => x.RoleId == userRole.Id));
            Assert.True(await db.UserRoles.AnyAsync(x => x.RoleId == organizerRole.Id && x.UserId == owner.Id));
            Assert.False(await db.UserRoles.AnyAsync(x => x.RoleId == organizerRole.Id && x.UserId == attendee.Id));
            Assert.True(await db.UserRoles.AnyAsync(x => x.RoleId == existingRole.Id && x.UserId == attendee.Id));
            var stamp = await SecurityStampAsync(db, owner.Id);
            Assert.NotEqual("before", stamp);
            await migrator.MigrateAsync(RolesMigration); db.ChangeTracker.Clear();
            Assert.Equal(stamp, await SecurityStampAsync(db, owner.Id));
        }
        finally
        {
            Assert.Equal(databaseName + "_roles", db.Database.GetDbConnection().Database);
            await db.Database.EnsureDeletedAsync();
        }
    }

    // Raw SQL: the current ApplicationUser model has columns that older schemas lack.
    private static async Task<string> SecurityStampAsync(EventPilotDbContext db, int userId) =>
        (await db.Database.SqlQuery<string>($"SELECT [SecurityStamp] AS [Value] FROM [AspNetUsers] WHERE [Id] = {userId}").ToListAsync()).Single();

    private const string RolesMigration = "20260920165357_AddUserAndOrganizerRoles";

    // Matches the Events schema before AddWorkspaces (no WorkspaceId column).
    private static async Task<Guid> InsertLegacyEventAsync(EventPilotDbContext db, int organizerId, bool isDeleted = false,
        int daysFromNow = -2)
    {
        var id = Guid.NewGuid();
        var start = DateTime.UtcNow.AddDays(daysFromNow);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO Events (Id, OrganizerUserId, Title, Description, Location, StartAt, EndAt, Capacity, Price,
                Status, Category, IsDeleted, CreatedAt)
            VALUES ({id}, {organizerId}, {"Old"}, {"Old"}, {"Paris"}, {start}, {start.AddDays(1)}, 1, 0, 1, 0, {isDeleted}, {DateTime.UtcNow})
            """);
        return id;
    }

    private static async Task<int> InsertLegacyUserAsync(EventPilotDbContext db, string userName, string firstName, string lastName)
    {
        var normalized = userName.ToUpperInvariant();
        var ids = await db.Database.SqlQuery<int>($"""
            INSERT INTO AspNetUsers (UserName, NormalizedUserName, FirstName, LastName, SecurityStamp,
                EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount)
            OUTPUT INSERTED.Id
            VALUES ({userName}, {normalized}, {firstName}, {lastName}, {"before"}, 0, 0, 0, 0, 0)
            """).ToListAsync();
        return ids.Single();
    }
}
