namespace EventPilot.Web;

// Startup validation for the separately hosted React frontend: the base URL used in
// password-reset emails and the browser origins allowed to call the API.
public static class FrontendConfiguration
{
    public const string CorsPolicy = "Frontend";

    public static Uri GetFrontendBaseUri(IConfiguration configuration)
    {
        var value = configuration["Frontend:BaseUrl"];
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidOperationException(
                "Frontend:BaseUrl must be an absolute HTTP(S) URL without credentials, a query, or a fragment.");
        }

        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    // An empty list is valid and means no browser origin may call the API cross-origin.
    public static string[] GetAllowedOrigins(IConfiguration configuration)
    {
        var configured = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        return configured.Select(origin =>
        {
            if (origin.Contains('*')
                || !Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || !string.IsNullOrEmpty(uri.UserInfo)
                || uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            {
                throw new InvalidOperationException(
                    "Cors:AllowedOrigins entries must be explicit HTTP(S) origins such as https://app.example.com, without wildcards or paths.");
            }

            return uri.GetLeftPart(UriPartial.Authority);
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
