using EventPilot.Application.Common.Exceptions;
using EventPilot.Application.Registrations.Common.Exceptions;
using EventPilot.Web;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EventPilot.Tests;

[Trait("Category", "Unit")]
public sealed class ApiExceptionHandlerTests
{
    [Fact]
    public async Task Validation_errors_are_distinct_and_keep_the_standard_message()
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = ApiContext(services);
        var error = new ValidationException(new[]
        {
            new ValidationFailure("Title", "Title is required."),
            new ValidationFailure("Title", "Title is required."),
            new ValidationFailure("Capacity", "Capacity must be positive.")
        });

        await Handle(context, error);

        Assert.Equal(400, context.Response.StatusCode);
        using var body = await ReadBody(context);
        Assert.Equal("Validation failed.", body.RootElement.GetProperty("message").GetString());
        Assert.Equal(new[] { "Title is required.", "Capacity must be positive." },
            body.RootElement.GetProperty("errors").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Validation_without_field_errors_keeps_its_message_in_errors()
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = ApiContext(services);

        await Handle(context, new ValidationException("Invalid reset request."));

        using var body = await ReadBody(context);
        Assert.Equal("Invalid reset request.", body.RootElement.GetProperty("errors")[0].GetString());
    }

    [Theory]
    [InlineData(true, 409, "Event changed. Reload and retry.")]
    [InlineData(false, 500, "An unexpected error occurred.")]
    public async Task Internal_exception_messages_are_not_exposed(bool concurrency, int status, string message)
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = ApiContext(services);
        Exception error = concurrency
            ? new DbUpdateConcurrencyException("private database details")
            : new InvalidOperationException("private database details");

        await Handle(context, error);

        Assert.Equal(status, context.Response.StatusCode);
        using var body = await ReadBody(context);
        Assert.Equal(message, body.RootElement.GetProperty("message").GetString());
        Assert.DoesNotContain("private database details", body.RootElement.ToString());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/swagger/index.html")]
    [InlineData("/health/ready")]
    public async Task Errors_outside_api_routes_also_get_the_safe_json_envelope(string path)
    {
        // The application is a pure API: no page handler exists to fall back to.
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = ApiContext(services);
        context.Request.Path = path;

        Assert.True(await Handle(context, new InvalidOperationException("private database details")));

        Assert.Equal(500, context.Response.StatusCode);
        using var body = await ReadBody(context);
        Assert.False(body.RootElement.GetProperty("isSuccess").GetBoolean());
        Assert.Equal("An unexpected error occurred.", body.RootElement.GetProperty("message").GetString());
        Assert.DoesNotContain("private database details", body.RootElement.ToString());
    }

    private static DefaultHttpContext ApiContext(IServiceProvider services)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = "/api/events";
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static ValueTask<bool> Handle(HttpContext context, Exception error) =>
        new ApiExceptionHandler(NullLogger<ApiExceptionHandler>.Instance).TryHandleAsync(context, error, default);

    private static Task<JsonDocument> ReadBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return JsonDocument.ParseAsync(context.Response.Body);
    }

    [Theory]
    [InlineData("full", 409)]
    [InlineData("already-registered", 409)]
    [InlineData("not-found", 404)]
    [InlineData("missing-key", 404)]
    [InlineData("forbidden", 403)]
    [InlineData("unauthorized", 401)]
    public async Task Domain_failures_have_expected_json_status_and_message(string failure, int expected)
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = "/api/events/test/registrations";
        context.Response.Body = new MemoryStream();
        Exception error = failure switch {
            "full" => new BusinessRuleException("Event is full."),
            "already-registered" => new AlreadyRegisteredException("You have already registered for this event."),
            "not-found" => new NotFoundException("Registration not found."),
            "missing-key" => new KeyNotFoundException("Event not found."),
            "forbidden" => new ForbiddenException("You may only manage your own events."),
            _ => new UnauthorizedAccessException("Authentication required.")
        };
        Assert.True(await new ApiExceptionHandler(NullLogger<ApiExceptionHandler>.Instance)
            .TryHandleAsync(context, error, default));
        Assert.Equal(expected, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        Assert.Contains("\"isSuccess\":false", body);
        Assert.Contains(error.Message, body);
    }
}
