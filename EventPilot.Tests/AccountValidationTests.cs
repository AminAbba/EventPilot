using EventPilot.Application.Auth;
using EventPilot.Application.Auth.Commands.ResetPassword;
using EventPilot.Application.Users.Commands.CreateUser;
using EventPilot.Application.Users.Commands.UpdateUser;
using EventPilot.Application.Users.Dtos;
using Xunit;

namespace EventPilot.Tests;

[Trait("Category", "Unit")]
public sealed class AccountValidationTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("https://cdn.example.com/avatar.png", true)]
    [InlineData("http://cdn.example.com/avatar.png", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:image/png;base64,AAAA", false)]
    [InlineData("ftp://cdn.example.com/avatar.png", false)]
    [InlineData("avatar.png", false)]
    public void Signup_accepts_only_absolute_http_avatar_urls(string? avatarUrl, bool valid) =>
        Assert.Equal(valid, new CreateUserCommandValidator().Validate(Signup(avatarUrl: avatarUrl)).IsValid);

    [Theory]
    [InlineData("email")] [InlineData("password")] [InlineData("firstName")] [InlineData("lastName")]
    public void Signup_rejects_invalid_identity_fields(string field)
    {
        var command = field switch
        {
            "email" => Signup(email: "not-an-email"),
            "password" => Signup(password: "Short1!"),
            "firstName" => Signup(firstName: " "),
            _ => Signup(lastName: new string('x', 101))
        };
        Assert.False(new CreateUserCommandValidator().Validate(command).IsValid);
        Assert.True(new CreateUserCommandValidator().Validate(Signup()).IsValid);
    }

    [Fact]
    public void Password_reset_rejects_bad_email_short_password_and_oversized_token()
    {
        var validator = new ResetPasswordCommandValidator();
        Assert.True(validator.Validate(new ResetPasswordCommand("a@example.com", "token", "LongEnough1!")).IsValid);
        Assert.False(validator.Validate(new ResetPasswordCommand("not-an-email", "token", "LongEnough1!")).IsValid);
        Assert.False(validator.Validate(new ResetPasswordCommand("a@example.com", "token", "Short1!")).IsValid);
        Assert.False(validator.Validate(new ResetPasswordCommand("a@example.com", new string('t', 4097), "LongEnough1!")).IsValid);
    }

    [Theory]
    [InlineData("+31 6 1234 5678", true)]
    [InlineData("(020) 123-4567", true)]
    [InlineData("1234", false)]
    [InlineData("++31612345678", false)]
    [InlineData("+31 6 1234 5678 ext. 9", false)]
    [InlineData("", false)]
    public void Profile_phone_numbers_must_look_like_phone_numbers(string phone, bool valid) =>
        Assert.Equal(valid, new UpdateUserCommandValidator()
            .Validate(new UpdateUserCommand(new UpdateUserProfileDto { PhoneNumber = phone })).IsValid);

    [Fact]
    public void Empty_profile_patch_is_valid_but_missing_body_is_not()
    {
        Assert.True(new UpdateUserCommandValidator().Validate(new UpdateUserCommand(new UpdateUserProfileDto())).IsValid);
        Assert.False(new UpdateUserCommandValidator().Validate(new UpdateUserCommand(null!)).IsValid);
    }

    private static CreateUserCommand Signup(string email = "new@example.com", string password = "StrongPassword1!",
        string firstName = "First", string lastName = "Last", string? avatarUrl = null) =>
        new(email, password, firstName, lastName, avatarUrl);
}
