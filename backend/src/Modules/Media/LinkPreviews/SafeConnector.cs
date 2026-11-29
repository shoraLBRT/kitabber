using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>The addresses of a host name; behind an interface so tests answer without DNS.</summary>
public interface IDnsResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct);
}

/// <summary>The system resolver.</summary>
public sealed class SystemDnsResolver : IDnsResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Dns.GetHostAddressesAsync(host, ct);
}

/// <summary>A link or one of its redirects names an address the server does not connect to (ADR-0138).</summary>
public sealed class LinkAddressBlockedException(string host)
    : Exception($"The link's host '{host}' is not a public address.")
{
    public string Host { get; } = host;
}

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

/// <summary>
/// The connection of the link-preview client (ADR-0138): the host is resolved here, every address it resolves to must
/// be public, and the socket is connected to one of those very addresses. Nothing resolves the name a second time, so
/// a DNS answer that changes between the check and the connection (rebinding) cannot point it inside.
/// </summary>
public sealed class SafeConnector(IDnsResolver resolver, Func<IPAddress, bool>? isAllowed = null)
{
    private readonly Func<IPAddress, bool> _isAllowed = isAllowed ?? PublicAddresses.IsPublic;

    /// <summary>The handler's <see cref="SocketsHttpHandler.ConnectCallback"/>.</summary>
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var endpoint = context.DnsEndPoint;
        var host = endpoint.Host.Trim('[', ']');
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await resolver.ResolveAsync(host, ct);
        if (addresses.Length == 0 || !addresses.All(_isAllowed))
        {
            // One address inside is enough to refuse: which of them a connection would take is not ours to bet on.
            throw new LinkAddressBlockedException(host);
        }

        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException exception)
            {
                socket.Dispose();
                last = exception;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw last!;
    }
}
