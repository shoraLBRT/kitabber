using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// Reads a link over HTTP for its preview (E06-10, ADR-0138). The client's handler connects through
/// <see cref="SafeConnector"/>, so only public addresses are reached; redirects are followed here, at most
/// <see cref="MaxRedirects"/>, each one checked by <see cref="LinkUrls"/> and connected through the same rule; the whole
/// reading has a timeout and the body a byte cap counted after decompression. A provider of the oEmbed allow list is
/// asked first; any other link, or a provider that does not answer, is read as an HTML page up to its <c>&lt;/head&gt;</c>.
/// </summary>
public sealed partial class HttpLinkPreviewFetcher(
    HttpClient http, LinkPreviewSettings settings, ILogger<HttpLinkPreviewFetcher> logger) : ILinkPreviewFetcher
{
    /// <summary>The name of the client in <c>IHttpClientFactory</c>.</summary>
    public const string ClientName = "media.link-preview";

    public const int MaxRedirects = 3;

    /// <summary>The most bytes of an oEmbed answer; a longer one is no answer.</summary>
    public const int MaxOEmbedBytes = 64 * 1024;

    private const int _chunk = 16 * 1024;
    private const int _headEndLength = 6;

    /// <summary>
    /// The handler of the client: connections only through <paramref name="connector"/>, no proxy (it would connect in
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

    public async Task<LinkPreviewFetch> FetchAsync(Uri url, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(url);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.Timeout);
        try
        {
            if (LinkUrls.Check(url, settings) is not { } checkedUrl)
            {
                return LinkPreviewFetch.Failed(LinkPreviewFailure.Blocked);
            }

            var provider = OEmbedProviders.Match(checkedUrl);
            if (provider is not null && await OEmbedAsync(checkedUrl, provider, timeout.Token) is { } embedded)
            {
                return LinkPreviewFetch.Of(embedded);
            }

            return await PageAsync(checkedUrl, provider, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            LogFailed(logger, url.IdnHost, LinkPreviewFailure.TimedOut);
            return LinkPreviewFetch.Failed(LinkPreviewFailure.TimedOut);
        }
        catch (FetchException exception)
        {
            LogFailed(logger, url.IdnHost, exception.Failure);
            return LinkPreviewFetch.Failed(exception.Failure);
        }
        catch (HttpRequestException exception) when (Blocked(exception))
        {
            LogFailed(logger, url.IdnHost, LinkPreviewFailure.Blocked);
            return LinkPreviewFetch.Failed(LinkPreviewFailure.Blocked);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or RegexMatchTimeoutException)
        {
            LogFailed(logger, url.IdnHost, LinkPreviewFailure.Failed);
            return LinkPreviewFetch.Failed(LinkPreviewFailure.Failed);
        }
    }

    private async Task<LinkPreview?> OEmbedAsync(Uri url, OEmbedMatch provider, CancellationToken ct)
    {
        try
        {
            var (response, _) = await SendAsync(provider.Endpoint, "application/json", ct);
            using (response)
            {
                if (!response.IsSuccessStatusCode || !IsJson(response.Content.Headers.ContentType?.MediaType))
                {
                    return null;
                }

                var (bytes, complete) = await ReadAsync(response.Content, MaxOEmbedBytes, stopAtHeadEnd: false, ct);
                return complete ? PreviewParsing.FromOEmbed(url, provider, bytes) : null;
            }
        }
        catch (FetchException)
        {
            // The page itself is read next: its Open Graph tags give a card without the provider's metadata.
            return null;
        }
        catch (HttpRequestException exception) when (!Blocked(exception))
        {
            return null;
        }
    }

    private async Task<LinkPreviewFetch> PageAsync(Uri url, OEmbedMatch? provider, CancellationToken ct)
    {
        var (response, final) = await SendAsync(url, "text/html,application/xhtml+xml;q=0.9", ct);
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new FetchException(LinkPreviewFailure.Failed);
            }

            var type = response.Content.Headers.ContentType;
            if (type?.MediaType is not ("text/html" or "application/xhtml+xml"))
            {
                throw new FetchException(LinkPreviewFailure.UnsupportedType);
            }

            // A page longer than the cap is cut there: its head is what the preview needs.
            var (bytes, _) = await ReadAsync(response.Content, settings.MaxBytes, stopAtHeadEnd: true, ct);
            var html = PreviewParsing.Decode(bytes, type.CharSet);
            return LinkPreviewFetch.Of(PreviewParsing.FromHtml(final, html, provider));
        }
    }

    /// <summary>The answer of <paramref name="url"/> after the redirects, and the address it came from.</summary>
    private async Task<(HttpResponseMessage Response, Uri Url)> SendAsync(Uri url, string accept, CancellationToken ct)
    {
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
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("LinkPreview", "1.0"));
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
            {
                return (response, current);
            }

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null || hop >= MaxRedirects)
            {
                throw new FetchException(LinkPreviewFailure.Failed);
            }

            var next = location.IsAbsoluteUri ? location : new Uri(current, location);
            current = LinkUrls.Check(next, settings) ?? throw new FetchException(LinkPreviewFailure.Blocked);
        }
    }

    /// <summary>
    /// At most <paramref name="cap"/> bytes of the body, stopping after <c>&lt;/head</c> when asked; complete is false
    /// when the body went on past the cap.
    /// </summary>
    private static async Task<(byte[] Bytes, bool Complete)> ReadAsync(
        HttpContent content, int cap, bool stopAtHeadEnd, CancellationToken ct)
    {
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

                Array.Resize(ref buffer, Math.Min(cap, buffer.Length * 2));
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

    private static bool IsJson(string? mediaType) =>
        mediaType is "application/json" or "text/json" || (mediaType?.EndsWith("+json", StringComparison.Ordinal) ?? false);

    private static bool Blocked(HttpRequestException exception) =>
        exception.InnerException is LinkAddressBlockedException
        || exception.InnerException?.InnerException is LinkAddressBlockedException;

    private sealed class FetchException(LinkPreviewFailure failure) : Exception(failure.ToString())
    {
        public LinkPreviewFailure Failure { get; } = failure;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "No preview of a link to {Host}: {Failure}.")]
    private static partial void LogFailed(ILogger logger, string host, LinkPreviewFailure failure);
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
