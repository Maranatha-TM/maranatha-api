namespace Maranatha.Api.Setup;

public sealed class CorsOptions
{
    public const string SectionName = "Cors";

    /// <summary>
    /// Exact origins allowed to call the API from a browser, e.g.
    /// https://maranathatm.ro. The web app and the API are different origins now
    /// (the site calling the API on another host), so the browser needs this.
    /// </summary>
    public string[] Origins { get; set; } = [];

    /// <summary>
    /// Origin suffixes allowed too, for Cloudflare Pages PR previews whose
    /// hostname is a per-branch hash, e.g. ".maranatha-web.pages.dev".
    /// </summary>
    public string[] OriginSuffixes { get; set; } = [];
}

public static class CorsSetup
{
    public const string PolicyName = "maranatha";

    public static IServiceCollection AddMaranathaCors(
        this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(CorsOptions.SectionName).Get<CorsOptions>()
            ?? new CorsOptions();

        services.AddCors(cors => cors.AddPolicy(CorsSetup.PolicyName, policy => policy
            // Bearer tokens, not cookies — so no AllowCredentials; any origin on the
            // list may send an Authorization header and read the response.
            .SetIsOriginAllowed(origin =>
                options.Origins.Contains(origin, StringComparer.OrdinalIgnoreCase)
                || options.OriginSuffixes.Any(suffix =>
                    Uri.TryCreate(origin, UriKind.Absolute, out var u)
                    && u.Host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
            .AllowAnyHeader()
            .AllowAnyMethod()));

        return services;
    }
}
