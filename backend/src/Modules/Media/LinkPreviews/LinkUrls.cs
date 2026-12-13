using System.Net;
using Platform.Http.Outbound;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// Rules for the address a link names (ADR-0138): an absolute http or https URL of at most
/// <see cref="MaxLength"/> characters, with no user name or password, on an allowed port, whose host, when it is an IP
/// literal, is public. The fragment is dropped: it never reaches the server.
/// </summary>
public static class LinkUrls
{
    public const int MaxLength = 2048;

    /// <summary>The link to read, or null when it breaks a rule.</summary>
    public static Uri? Parse(string? value, LinkPreviewSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength
            || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url))
        {
            return null;
        }

        return Check(url, settings);
    }

    /// <summary><paramref name="url"/> without its fragment, or null when it breaks a rule.</summary>
    public static Uri? Check(Uri url, LinkPreviewSettings settings)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(settings);
        if (!url.IsAbsoluteUri
            || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
            || url.UserInfo.Length > 0
            || !settings.AllowedPorts.Contains(url.Port)
            || url.AbsoluteUri.Length > MaxLength)
        {
            return null;
        }

        switch (url.HostNameType)
        {
            case UriHostNameType.Dns:
                break;
            case UriHostNameType.IPv4 or UriHostNameType.IPv6:
                if (!IPAddress.TryParse(url.IdnHost.Trim('[', ']'), out var address) || !PublicAddresses.IsPublic(address))
                {
                    return null;
                }

                break;
            default:
                return null;
        }

        return url.Fragment.Length == 0 ? url : new UriBuilder(url) { Fragment = string.Empty }.Uri;
    }
}
