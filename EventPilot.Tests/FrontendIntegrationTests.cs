using System.Net;
using EventPilot.Application.Events.Interfaces;
using EventPilot.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace EventPilot.Tests;

// The React + TypeScript frontend is hosted separately and calls the API cross-origin.
public sealed partial class SqlIntegrationTests
{
    private static HttpRequestMessage FromOrigin(HttpMethod method, string path, string origin)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Origin", origin);
        return request;
    }

    [Fact]
    public async Task Cors_allows_the_configured_frontend_origin_on_success_and_error_responses()
    {
        await using var api = Api();
        using var client = Client(api);

        var listing = await client.SendAsync(FromOrigin(HttpMethod.Get, "/api/events", TestFrontendOrigin));
        Assert.Equal(HttpStatusCode.OK, listing.StatusCode);
        Assert.Equal(TestFrontendOrigin, listing.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains("X-Trace-Id", listing.Headers.GetValues("Access-Control-Expose-Headers").Single());

        // The browser must be able to read error envelopes too, or the React app only sees a network error.
        var unauthorized = await client.SendAsync(FromOrigin(HttpMethod.Get, "/api/users/me", TestFrontendOrigin));
        await AssertError(unauthorized, HttpStatusCode.Unauthorized);
        Assert.Equal(TestFrontendOrigin, unauthorized.Headers.GetValues("Access-Control-Allow-Origin").Single());

        var preflight = FromOrigin(HttpMethod.Options, "/api/events", TestFrontendOrigin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
        var preflightResponse = await client.SendAsync(preflight);
        Assert.Equal(HttpStatusCode.NoContent, preflightResponse.StatusCode);
        Assert.Equal(TestFrontendOrigin, preflightResponse.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains("POST", preflightResponse.Headers.GetValues("Access-Control-Allow-Methods").Single());
        Assert.False(preflightResponse.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task Cors_headers_survive_the_exception_handler()
    {
        // The exception handler clears the response before writing the envelope.
        await using var api = Api().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IEventRepository>();
            services.AddScoped<IEventRepository, FailingEventRepository>();
        }));
        using var client = Client(api);

        var response = await client.SendAsync(FromOrigin(HttpMethod.Get, "/api/events", TestFrontendOrigin));

        await AssertError(response, HttpStatusCode.InternalServerError);
        Assert.Equal(TestFrontendOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://app.eventpilot.test")] // Same host, different scheme.
    [InlineData("https://app.eventpilot.test:8443")]
    [InlineData("null")]
    public async Task Cors_ignores_origins_that_are_not_configured(string origin)
    {
        await using var api = Api();
        using var client = Client(api);

        var simple = await client.SendAsync(FromOrigin(HttpMethod.Get, "/api/events", origin));
        Assert.Equal(HttpStatusCode.OK, simple.StatusCode);
        Assert.False(simple.Headers.Contains("Access-Control-Allow-Origin"));

        var preflight = FromOrigin(HttpMethod.Options, "/api/events", origin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        var preflightResponse = await client.SendAsync(preflight);
        Assert.False(preflightResponse.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(preflightResponse.Headers.Contains("Access-Control-Allow-Methods"));
    }
}

[Trait("Category", "Unit")]
public sealed class FrontendConfigurationTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(x => new KeyValuePair<string, string?>(x.Key, x.Value)))
            .Build();

    [Theory]
    [InlineData("https://app.example.com", "https://app.example.com/")]
    [InlineData("https://app.example.com/portal", "https://app.example.com/portal/")]
    [InlineData("http://localhost:5173/", "http://localhost:5173/")]
    public void Frontend_base_url_is_normalized_with_a_trailing_slash(string configured, string expected)
    {
        Assert.Equal(expected, FrontendConfiguration.GetFrontendBaseUri(Config(("Frontend:BaseUrl", configured))).AbsoluteUri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/relative")]
    [InlineData("ftp://app.example.com/")]
    [InlineData("https://user:secret@app.example.com/")]
    [InlineData("https://app.example.com/?next=evil")]
    [InlineData("https://app.example.com/#fragment")]
    public void Frontend_base_url_must_be_a_safe_absolute_http_url(string? configured)
    {
        var config = configured is null ? Config() : Config(("Frontend:BaseUrl", configured));
        Assert.Throws<InvalidOperationException>(() => FrontendConfiguration.GetFrontendBaseUri(config));
    }

    [Fact]
    public void Allowed_origins_are_normalized_and_default_to_none()
    {
        Assert.Empty(FrontendConfiguration.GetAllowedOrigins(Config()));
        Assert.Equal(["http://localhost:5173", "https://app.example.com"], FrontendConfiguration.GetAllowedOrigins(Config(
            ("Cors:AllowedOrigins:0", "http://localhost:5173"),
            ("Cors:AllowedOrigins:1", "https://app.example.com/"),
            ("Cors:AllowedOrigins:2", "HTTPS://APP.EXAMPLE.COM"))));
    }

    [Theory]
    [InlineData("*")]
    [InlineData("https://*.example.com")]
    [InlineData("app.example.com")]
    [InlineData("ftp://app.example.com")]
    [InlineData("https://app.example.com/path")]
    [InlineData("https://user:secret@app.example.com")]
    public void Wildcard_or_malformed_origins_are_rejected_at_startup(string origin)
    {
        Assert.Throws<InvalidOperationException>(() =>
            FrontendConfiguration.GetAllowedOrigins(Config(("Cors:AllowedOrigins:0", origin))));
    }

    [Fact]
    public void Api_refuses_to_start_without_a_frontend_base_url()
    {
        using var api = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production"); // No Development appsettings or user secrets.
            builder.UseSetting("Jwt:Key", "OnlyForTests-0123456789-0123456789-0123456789");
            builder.UseSetting("Frontend:BaseUrl", "not-a-url");
        });
        var error = Assert.Throws<InvalidOperationException>(() => api.CreateClient());
        Assert.Contains("Frontend:BaseUrl", error.Message);
    }
}
