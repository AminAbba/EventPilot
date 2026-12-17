namespace EventPilot.Application.Abstractions.Auth;

// Base URL of the React app (with a trailing slash); emailed links point at its routes.
public sealed class FrontendLinkOptions
{
    public string BaseUrl { get; set; } = "";
}
