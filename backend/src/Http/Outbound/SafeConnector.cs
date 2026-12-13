using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Platform.Http.Outbound;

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

/// <summary>An outgoing request names an address the server does not connect to (ADR-0138, ADR-0263).</summary>
public sealed class AddressBlockedException(string host)
    : Exception($"The host '{host}' is not a public address.")
{
    public string Host { get; } = host;
}

/// <summary>
/// The connection of every client that calls an address a user gave (ADR-0138, ADR-0263): link previews, the upload
/// by link, the GIF search and browser push. The host is resolved here, every address it resolves to must
/// be public, and the socket is connected to one of those very addresses. Nothing resolves the name a second time, so
/// a DNS answer that changes between the check and the connection (rebinding) cannot point it inside.
/// </summary>
public sealed class SafeConnector(IDnsResolver resolver, Func<IPAddress, bool>? isAllowed = null)
{
    private readonly Func<IPAddress, bool> _isAllowed = isAllowed ?? PublicAddresses.IsPublic;

    /// <summary>
    /// A plain handler that connects only through this connector: no proxy (it would connect in our place), no cookies
    /// and no automatic redirects (a redirect could name an address inside).
    /// </summary>
    public SocketsHttpHandler CreateHandler() => new()
    {
        ConnectCallback = ConnectAsync,
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
    };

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
            throw new AddressBlockedException(host);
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
