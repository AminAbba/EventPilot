using System.Net;
using System.Net.Http.Json;
using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Abstractions.Models;
using EventPilot.Application.Common.Models;
using EventPilot.Application.Events.Dtos;
using EventPilot.Application.Registrations.Queries;
using EventPilot.Application.Users.Commands.DeleteAccount;
using EventPilot.Application.Users.Dtos;
using EventPilot.Domain.Entities;
using EventPilot.Domain.Enums;
using EventPilot.Infrastructure.Identity;
using EventPilot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EventPilot.Tests;

// Soft deletion relies on the ApplicationUser query filter plus filtered unique indexes
// (migration 20261027181431_addingUserSoftDeletion). DELETE /api/users/me performs the deletion;
// some tests flip IsDeleted directly to check what every other feature must do with the flag.
public sealed partial class SqlIntegrationTests
{
    [Fact]
    public async Task Soft_deleted_account_cannot_log_in_recover_or_keep_using_existing_tokens()
    {
        var mail = new CapturedMail();
        await using var api = AccountApi(mail);
        using var client = Client(api);
        await RegisterAccount(client);
        Authorize(client, (await LoginAccount(client)).AccessToken!);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/users/me")).StatusCode);

        await SoftDeleteAccount("account@example.com");

        await AssertError(await client.GetAsync("/api/users/me"), HttpStatusCode.Unauthorized);
        using var anonymous = Client(api);
        await AssertError(await anonymous.PostAsJsonAsync("/api/auth/login",
            new { email = "account@example.com", password = "StrongPassword1!" }), HttpStatusCode.Unauthorized);
        var recovery = await anonymous.PostAsJsonAsync("/api/auth/forgot-password", new { email = "account@example.com" });
        Assert.Equal(HttpStatusCode.OK, recovery.StatusCode); // Same generic answer as for unknown emails.
        Assert.Empty(mail.Messages);
    }

    [Fact]
    public async Task Soft_deleted_account_releases_its_email_for_a_new_signup()
    {
        await using var api = AccountApi(new CapturedMail());
        using var client = Client(api);
        await RegisterAccount(client);
        var original = await LoginAccount(client);

        await SoftDeleteAccount("account@example.com");
        await RegisterAccount(client, password: "ReplacementPassword2!");

        var replacement = await LoginAccount(client, "ReplacementPassword2!");
        Assert.NotEqual(original.UserId, replacement.UserId);
        Authorize(client, replacement.AccessToken!);
        var me = (await client.GetFromJsonAsync<ApiResult<MeDto>>("/api/users/me"))!.Data!;
        Assert.Equal(replacement.UserId, me.Id);
        Assert.Equal([AppRoles.User], me.Roles);
        await using var db = new EventPilotDbContext(options);
        Assert.Equal(2, await db.Users.IgnoreQueryFilters().CountAsync(x => x.NormalizedEmail == "ACCOUNT@EXAMPLE.COM"));
        Assert.Equal(1, await db.Users.CountAsync(x => x.NormalizedEmail == "ACCOUNT@EXAMPLE.COM"));
    }

    [Fact]
    public async Task Database_keeps_email_and_username_unique_only_among_active_accounts()
    {
        static ApplicationUser Account(string userName, string email) => new()
        {
            UserName = userName, NormalizedUserName = userName.ToUpperInvariant(),
            Email = email, NormalizedEmail = email.ToUpperInvariant(),
            SecurityStamp = "integration-test-stamp", FirstName = "Unique", LastName = "Account"
        };
        await using (var db = new EventPilotDbContext(options))
        {
            db.Users.Add(Account("original", "duplicate@example.com"));
            await db.SaveChangesAsync();
        }
        // Bypass Identity's own checks: the database must still refuse active duplicates.
        foreach (var clash in new[] { Account("other", "duplicate@example.com"), Account("original", "other@example.com") })
        {
            await using var db = new EventPilotDbContext(options);
            db.Users.Add(clash);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await SoftDeleteAccount("duplicate@example.com");

        await using (var db = new EventPilotDbContext(options))
        {
            db.Users.Add(Account("original", "duplicate@example.com"));
            await db.SaveChangesAsync();
            Assert.Equal(2, await db.Users.IgnoreQueryFilters().CountAsync(x => x.NormalizedUserName == "ORIGINAL"));
        }
    }

    private static HttpRequestMessage DeleteAccountRequest(string password) =>
        new(HttpMethod.Delete, "/api/users/me") { Content = JsonContent.Create(new { password }) };

    private async Task<Guid> AddEvent(int organizerId, TimeSpan startsIn, TimeSpan lasts,
        EventStatus status = EventStatus.Published, int capacity = 1)
    {
        await using var db = new EventPilotDbContext(options);
        var ev = new Event { Id = Guid.NewGuid(), Title = "Soft delete", Description = "Test", Location = "Test",
            Capacity = capacity, Status = status, OrganizerUserId = organizerId,
            StartAt = DateTime.UtcNow.Add(startsIn), EndAt = DateTime.UtcNow.Add(startsIn + lasts) };
        db.Events.Add(ev);
        await db.SaveChangesAsync();
        return ev.Id;
    }

    private async Task AddConfirmedRegistration(Guid eventId, int userId)
    {
        await using var db = new EventPilotDbContext(options);
        db.Registrations.Add(new Registration { EventId = eventId, UserId = userId, Status = RegistrationStatus.Confirmed,
            EmailSnapshot = $"user{userId}@example.com", FullNameSnapshot = "Snapshot" });
        await db.SaveChangesAsync();
    }

    private async Task<RegistrationStatus> RegistrationStatusOf(Guid eventId, int userId)
    {
        await using var db = new EventPilotDbContext(options);
        return await db.Registrations.Where(x => x.EventId == eventId && x.UserId == userId).Select(x => x.Status).SingleAsync();
    }

    [Fact]
    public async Task Deleting_an_account_frees_its_seats_in_upcoming_events_only()
    {
        await using var api = AccountApi(new CapturedMail());
        using var client = Client(api);
        await RegisterAccount(client);
        var login = await LoginAccount(client);
        var accountId = login.UserId!.Value;
        Authorize(client, login.AccessToken!);
        var upcoming = await AddEvent(1, TimeSpan.FromDays(1), TimeSpan.FromHours(2));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/events/{upcoming}/registrations", null)).StatusCode);
        var started = await AddEvent(1, TimeSpan.FromHours(-1), TimeSpan.FromHours(3));
        await AddConfirmedRegistration(started, accountId);
        using var attendee = Client(api, 3);
        await AssertError(await attendee.PostAsync($"/api/events/{upcoming}/registrations", null), HttpStatusCode.Conflict);
        byte[] versionBefore;
        await using (var db = new EventPilotDbContext(options))
            versionBefore = (await db.Events.SingleAsync(x => x.Id == upcoming)).RowVersion;

        var response = await client.SendAsync(DeleteAccountRequest("StrongPassword1!"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<ApiResult<AccountDeletionResult>>())!.Data!;
        Assert.Equal(new AccountDeletionResult(RegistrationsCancelled: 1, EventsCancelled: 0), result);
        Assert.Equal(RegistrationStatus.Cancelled, await RegistrationStatusOf(upcoming, accountId));
        // Attendance of an event that already started stays as history.
        Assert.Equal(RegistrationStatus.Confirmed, await RegistrationStatusOf(started, accountId));
        await using (var db = new EventPilotDbContext(options))
        {
            // A new rowversion is what makes versioned cache entries for the event stop being served.
            var versionAfter = (await db.Events.SingleAsync(x => x.Id == upcoming)).RowVersion;
            Assert.NotEqual(Convert.ToHexString(versionBefore), Convert.ToHexString(versionAfter));
        }
        // The freed seat is available, and the deleted account's token no longer works.
        Assert.Equal(HttpStatusCode.OK, (await attendee.PostAsync($"/api/events/{upcoming}/registrations", null)).StatusCode);
        await AssertError(await client.GetAsync("/api/users/me"), HttpStatusCode.Unauthorized);
        await using (var db = new EventPilotDbContext(options))
        {
            var deleted = await db.Users.IgnoreQueryFilters().SingleAsync(x => x.Id == accountId);
            Assert.True(deleted.IsDeleted);
            Assert.NotNull(deleted.DeletedAt);
        }
    }

    [Fact]
    public async Task Deleting_an_organizer_cancels_and_hides_their_events_that_have_not_ended()
    {
        await using var api = AccountApi(new CapturedMail());
        using var client = Client(api);
        await RegisterAccount(client);
        Authorize(client, (await LoginAccount(client)).AccessToken!);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/users/me/organizer", null)).StatusCode);
        var login = await LoginAccount(client);
        var organizerId = login.UserId!.Value;
        Authorize(client, login.AccessToken!);
        var published = await AddEvent(organizerId, TimeSpan.FromDays(1), TimeSpan.FromHours(2), capacity: 5);
        var ongoing = await AddEvent(organizerId, TimeSpan.FromHours(-1), TimeSpan.FromHours(3), capacity: 5);
        var draft = await AddEvent(organizerId, TimeSpan.FromDays(2), TimeSpan.FromHours(2), EventStatus.Draft);
        var ended = await AddEvent(organizerId, TimeSpan.FromDays(-2), TimeSpan.FromHours(2), capacity: 5);
        var otherOrganizers = await AddEvent(1, TimeSpan.FromDays(1), TimeSpan.FromHours(2));
        await AddConfirmedRegistration(published, 3);
        await AddConfirmedRegistration(ended, 4);
        using var anonymous = Client(api);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"/api/events/{published}")).StatusCode);

        var response = await client.SendAsync(DeleteAccountRequest("StrongPassword1!"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<ApiResult<AccountDeletionResult>>())!.Data!;
        Assert.Equal(new AccountDeletionResult(RegistrationsCancelled: 0, EventsCancelled: 3), result);
        var listing = (await anonymous.GetFromJsonAsync<ApiResult<PagedResult<EventDto>>>("/api/events?pageSize=100"))!.Data!;
        Assert.DoesNotContain(listing.Items, x => x.Id == published || x.Id == ongoing);
        Assert.Contains(listing.Items, x => x.Id == otherOrganizers);
        await AssertError(await anonymous.GetAsync($"/api/events/{published}"), HttpStatusCode.NotFound);
        await using var db = new EventPilotDbContext(options);
        var statuses = await db.Events.Where(x => x.OrganizerUserId == organizerId).ToDictionaryAsync(x => x.Id, x => x.Status);
        Assert.Equal(EventStatus.Cancelled, statuses[published]);
        Assert.Equal(EventStatus.Cancelled, statuses[ongoing]);
        Assert.Equal(EventStatus.Cancelled, statuses[draft]);
        Assert.Equal(EventStatus.Published, statuses[ended]); // Ended events stay as history.
        Assert.Equal(RegistrationStatus.Cancelled, await RegistrationStatusOf(published, 3));
        Assert.Equal(RegistrationStatus.Confirmed, await RegistrationStatusOf(ended, 4));
        // Attendees still see the cancelled event in their own history.
        using var attendee = Client(api, 3);
        var history = (await attendee.GetFromJsonAsync<ApiResult<PagedResult<MyRegistrationDto>>>("/api/users/me/registrations"))!.Data!;
        Assert.Contains(history.Items, x => x.EventId == published);
    }

    [Fact]
    public async Task Account_deletion_requires_the_current_password_and_changes_nothing_otherwise()
    {
        await using var api = AccountApi(new CapturedMail());
        using var client = Client(api);
        await RegisterAccount(client);
        Authorize(client, (await LoginAccount(client)).AccessToken!);

        await AssertError(await client.SendAsync(DeleteAccountRequest("WrongPassword1!")), HttpStatusCode.BadRequest);
        await AssertError(await client.SendAsync(DeleteAccountRequest("")), HttpStatusCode.BadRequest);
        using var anonymous = Client(api);
        await AssertError(await anonymous.SendAsync(DeleteAccountRequest("StrongPassword1!")), HttpStatusCode.Unauthorized);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/users/me")).StatusCode);
    }

    [Fact]
    public async Task Seat_store_rejects_registrations_for_a_soft_deleted_account()
    {
        // Covers a registration racing the deletion: the token was valid when the request started.
        var id = await Event(capacity: 2);
        await using (var deleting = new EventPilotDbContext(options))
            await deleting.Users.Where(x => x.Id == 5).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Register(id, 5));

        await using var db = new EventPilotDbContext(options);
        Assert.False(await db.Registrations.AnyAsync(x => x.EventId == id));
    }

    private async Task SoftDeleteAccount(string email)
    {
        await using var db = new EventPilotDbContext(options);
        var user = await db.Users.SingleAsync(x => x.NormalizedEmail == email.ToUpperInvariant());
        user.IsDeleted = true;
        user.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }
}
