using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Platform.Http.Outbound;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// The HTTP client every outgoing reading of a link shares (ADR-0138): link previews (E06-10) and the upload by link
/// (E06-09). The handler connects only through <see cref="SafeConnector"/>; redirects are followed here, at most
/// <see cref="MaxRedirects"/>, each one checked by <see cref="LinkUrls"/>; a body is read up to a cap counted after
/// decompression. A failure is thrown as <see cref="LinkFetchException"/>; a blocked connection surfaces as an
/// <see cref="HttpRequestException"/> that <see cref="IsBlocked"/> recognises.
/// </summary>
public static class SafeHttp
{
    public const int MaxRedirects = 3;

    private const int _chunk = 16 * 1024;
    private const int _headEndLength = 6;

    /// <summary>
    /// The handler of a client: connections only through <paramref name="connector"/>, no proxy (it would connect in
    /// our place), no cookies, no automatic redirects, decompression by the handler so the cap counts what is read.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(SafeConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return new SocketsHttpHandler
        {
            ConnectCallback = connector.ConnectAsync,
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            MaxResponseHeadersLength = 64,
            MaxResponseDrainSize = 0,
        };
    }

    /// <summary>
    /// The answer of <paramref name="url"/> after the redirects, and the address it came from; headers only, the body
    /// is left to read. A redirect that breaks the URL rules is <see cref="LinkPreviewFailure.Blocked"/>; a redirect
    /// without a location or one too many is <see cref="LinkPreviewFailure.Failed"/>.
    /// </summary>
    public static async Task<(HttpResponseMessage Response, Uri Url)> SendAsync(
        HttpClient http, Uri url, string accept, string agent, LinkPreviewSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(url);
        var current = url;
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current)
            {
                // HTTP/1.1 or 2 only: HTTP/3 goes over QUIC, which does not pass through the ConnectCallback.
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            };
            request.Headers.Accept.ParseAdd(accept);
            request.Headers.AcceptLanguage.ParseAdd("ru,en;q=0.8");
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue(agent, "1.0"));
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
            {
                return (response, current);
            }

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null || hop >= MaxRedirects)
            {
                throw new LinkFetchException(LinkPreviewFailure.Failed);
            }

            var next = location.IsAbsoluteUri ? location : new Uri(current, location);
            current = LinkUrls.Check(next, settings) ?? throw new LinkFetchException(LinkPreviewFailure.Blocked);
        }
    }

    /// <summary>
    /// At most <paramref name="cap"/> bytes of the body, stopping after <c>&lt;/head</c> when asked; complete is false
    /// when the body went on past the cap (or announced a longer length, when not stopping at the head).
    /// </summary>
    public static async Task<(byte[] Bytes, bool Complete)> ReadAsync(
        HttpContent content, int cap, bool stopAtHeadEnd, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!stopAtHeadEnd && content.Headers.ContentLength > cap)
        {
            return ([], false);
        }

        await using var stream = await content.ReadAsStreamAsync(ct);
        var known = content.Headers.ContentLength is > 0 and var length && length < cap ? (int)length : 0;
        var buffer = new byte[known > 0 ? known : Math.Min(cap, 64 * 1024)];
        var read = 0;
        while (true)
        {
            if (read == buffer.Length)
            {
                if (buffer.Length == cap)
                {
                    // One byte more says whether the body was longer than the cap; nothing past it is read.
                    var probe = new byte[1];
                    return (buffer, await stream.ReadAsync(probe, ct) == 0);
                }

                Array.Resize(ref buffer, (int)Math.Min(cap, buffer.Length * 2L));
            }

            var count = await stream.ReadAsync(buffer.AsMemory(read, Math.Min(_chunk, buffer.Length - read)), ct);
            if (count == 0)
            {
                return (buffer[..read], true);
            }

            var from = Math.Max(0, read - _headEndLength);
            read += count;
            if (stopAtHeadEnd && buffer.AsSpan(from, read - from).ContainsHeadEnd())
            {
                return (buffer[..read], true);
            }
        }
    }

    /// <summary>Whether the request failed because <see cref="SafeConnector"/> refused the address.</summary>
    public static bool IsBlocked(HttpRequestException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.InnerException is AddressBlockedException
            || exception.InnerException?.InnerException is AddressBlockedException;
    }
}

/// <summary>A reading of a link that stops with <see cref="Failure"/> (ADR-0138).</summary>
public sealed class LinkFetchException(LinkPreviewFailure failure) : Exception(failure.ToString())
{
    public LinkPreviewFailure Failure { get; } = failure;
}

internal static class HeadEndSearch
{
    /// <summary>Whether the bytes hold <c>&lt;/head</c> in any case.</summary>
    public static bool ContainsHeadEnd(this Span<byte> bytes)
    {
        for (var i = 0; i + 6 <= bytes.Length; i++)
        {
            if (bytes[i] == (byte)'<' && bytes[i + 1] == (byte)'/'
                && (bytes[i + 2] | 0x20) == 'h' && (bytes[i + 3] | 0x20) == 'e'
                && (bytes[i + 4] | 0x20) == 'a' && (bytes[i + 5] | 0x20) == 'd')
            {
                return true;
            }
        }

        return false;
    }
}
