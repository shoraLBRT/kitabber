using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Net.Http.Headers;
using Platform.Modules.Identity.SignIn;

namespace Platform.Modules.Identity.External;

/// <summary>
/// Whether a browser navigation was started by a page of the site (ADR-0115): the site and the API may live on
/// different origins, so a page of the same site counts. The browser itself says who started the navigation
/// (<c>Sec-Fetch-Site</c>, no page can forge it); an older browser that does not is judged by its <c>Referer</c>.
/// Neither of them: not a page of the site.
/// </summary>
public static class SitePages
{
    private const string _fetchSite = "Sec-Fetch-Site";

    /// <summary>Whether a page on one of <paramref name="origins"/> (scheme, host, port and a slash) started the request.</summary>
    public static bool Started(HttpRequest request, IEnumerable<string> origins)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(origins);
        var site = request.Headers[_fetchSite].ToString();
        if (site.Length > 0)
        {
            return site is "same-origin" or "same-site";
        }

        return Uri.TryCreate(request.Headers[HeaderNames.Referer].ToString(), UriKind.Absolute, out var page)
            && origins.Contains(page.GetLeftPart(UriPartial.Authority) + "/", StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The origins of the site: those of its client's redirect addresses, and the API's own.</summary>
    public static IEnumerable<string> Origins(HttpRequest request, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(configuration);
        return (configuration[IdentitySettings.WebRedirectUrisKey] ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority) + "/" : null)
            .OfType<string>()
            .Append(new Uri($"{request.Scheme}://{request.Host.Value}/").AbsoluteUri);
    }
}
