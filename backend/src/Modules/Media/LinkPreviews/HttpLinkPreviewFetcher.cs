using System.Net.Http;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// Reads a link over HTTP for its preview (E06-10, ADR-0138) through <see cref="SafeHttp"/>: only public addresses are
/// reached, redirects are checked one by one, the whole reading has a timeout and the body a byte cap counted after
/// decompression. A provider of the oEmbed allow list is
/// asked first; any other link, or a provider that does not answer, is read as an HTML page up to its <c>&lt;/head&gt;</c>.
/// </summary>
public sealed partial class HttpLinkPreviewFetcher(
    HttpClient http, LinkPreviewSettings settings, ILogger<HttpLinkPreviewFetcher> logger) : ILinkPreviewFetcher
{
    /// <summary>The name of the client in <c>IHttpClientFactory</c>.</summary>
    public const string ClientName = "media.link-preview";

    /// <summary>The most bytes of an oEmbed answer; a longer one is no answer.</summary>
    public const int MaxOEmbedBytes = 64 * 1024;

    private const string _agent = "LinkPreview";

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
        catch (LinkFetchException exception)
        {
            LogFailed(logger, url.IdnHost, exception.Failure);
            return LinkPreviewFetch.Failed(exception.Failure);
        }
        catch (HttpRequestException exception) when (SafeHttp.IsBlocked(exception))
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
            var (response, _) = await SafeHttp.SendAsync(http, provider.Endpoint, "application/json", _agent, settings, ct);
            using (response)
            {
                if (!response.IsSuccessStatusCode || !IsJson(response.Content.Headers.ContentType?.MediaType))
                {
                    return null;
                }

                var (bytes, complete) = await SafeHttp.ReadAsync(response.Content, MaxOEmbedBytes, stopAtHeadEnd: false, ct);
                return complete ? PreviewParsing.FromOEmbed(url, provider, bytes) : null;
            }
        }
        catch (LinkFetchException)
        {
            // The page itself is read next: its Open Graph tags give a card without the provider's metadata.
            return null;
        }
        catch (HttpRequestException exception) when (!SafeHttp.IsBlocked(exception))
        {
            return null;
        }
    }

    private async Task<LinkPreviewFetch> PageAsync(Uri url, OEmbedMatch? provider, CancellationToken ct)
    {
        var (response, final) = await SafeHttp.SendAsync(http, url, "text/html,application/xhtml+xml;q=0.9", _agent, settings, ct);
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new LinkFetchException(LinkPreviewFailure.Failed);
            }

            var type = response.Content.Headers.ContentType;
            if (type?.MediaType is not ("text/html" or "application/xhtml+xml"))
            {
                throw new LinkFetchException(LinkPreviewFailure.UnsupportedType);
            }

            // A page longer than the cap is cut there: its head is what the preview needs.
            var (bytes, _) = await SafeHttp.ReadAsync(response.Content, settings.MaxBytes, stopAtHeadEnd: true, ct);
            var html = PreviewParsing.Decode(bytes, type.CharSet);
            return LinkPreviewFetch.Of(PreviewParsing.FromHtml(final, html, provider));
        }
    }

    private static bool IsJson(string? mediaType) =>
        mediaType is "application/json" or "text/json" || (mediaType?.EndsWith("+json", StringComparison.Ordinal) ?? false);

    [LoggerMessage(Level = LogLevel.Information, Message = "No preview of a link to {Host}: {Failure}.")]
    private static partial void LogFailed(ILogger logger, string host, LinkPreviewFailure failure);
}
