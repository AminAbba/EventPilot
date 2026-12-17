using System.Net;
using System.Net.Http.Json;
using EventPilot.Application.Abstractions.Auth;
using EventPilot.Application.Common.Models;
using EventPilot.Application.Users.Dtos;
using EventPilot.Infrastructure.Identity;
using EventPilot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EventPilot.Tests;

// Soft deletion relies on the ApplicationUser query filter plus filtered unique indexes
// (migration 20261027181431_addingUserSoftDeletion). There is no delete endpoint yet, so
// these tests flip IsDeleted directly and verify what every other feature must do with it.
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

    private async Task SoftDeleteAccount(string email)
    {
        await using var db = new EventPilotDbContext(options);
        var user = await db.Users.SingleAsync(x => x.NormalizedEmail == email.ToUpperInvariant());
        user.IsDeleted = true;
        user.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }
}
