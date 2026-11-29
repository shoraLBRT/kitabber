using System.Net.Http;
using Microsoft.Extensions.Logging;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media.UrlImports;

/// <summary>Why a picture at a link was not downloaded; the API folds the first three into one answer (ADR-0143).</summary>
public enum RemoteImageFailure
{
    /// <summary>The link or a redirect breaks the URL rules or names an address that is not public.</summary>
    Blocked,

    /// <summary>The download took longer than <see cref="UrlImportSettings.Timeout"/>.</summary>
    TimedOut,

    /// <summary>The connection failed, the status was not a success, or there were too many redirects.</summary>
    Failed,

    /// <summary>The bytes are not a JPEG, PNG, WebP or GIF picture, whatever the headers or the name say.</summary>
    UnsupportedType,

    /// <summary>The body is longer than the limit of an image upload, announced or counted after decompression.</summary>
    TooLarge,
}

/// <summary>A downloaded picture: its bytes, the format they showed and the address after the redirects.</summary>
public sealed record RemoteImage(byte[] Bytes, FileFormat Format, Uri Url);

/// <summary>The outcome of <see cref="RemoteImageDownloader.DownloadAsync"/>.</summary>
public sealed record RemoteImageDownload(RemoteImage? Image, RemoteImageFailure? Failure, long Limit = 0)
{
    public static RemoteImageDownload Failed(RemoteImageFailure failure, long limit = 0) => new(null, failure, limit);
}

/// <summary>
/// Downloads a picture by its link (E06-09, ADR-0143) through <see cref="SafeHttp"/> — the client of the link previews,
/// with its address rules, connector and manual redirects (ADR-0138). The body is read up to the limit of an image
/// upload (<see cref="MediaLimits.Image"/>), counted after decompression; the format is recognised from the bytes, and
/// the <c>Content-Type</c> of the answer is not trusted.
/// </summary>
public sealed partial class RemoteImageDownloader(
    HttpClient http,
    LinkPreviewSettings links,
    UrlImportSettings settings,
    MediaLimits limits,
    ILogger<RemoteImageDownloader> logger)
{
    /// <summary>The name of the client in <c>IHttpClientFactory</c>.</summary>
    public const string ClientName = "media.from-url";

    private const string _accept = "image/avif,image/webp,image/png,image/jpeg,image/gif;q=0.9,*/*;q=0.1";

    public async Task<RemoteImageDownload> DownloadAsync(Uri url, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (LinkUrls.Check(url, links) is not { } checkedUrl)
        {
            return RemoteImageDownload.Failed(RemoteImageFailure.Blocked);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.Timeout);
        var cap = (int)Math.Min(limits.Image, Array.MaxLength);
        try
        {
            var (response, final) = await SafeHttp.SendAsync(http, checkedUrl, _accept, "MediaImport", links, timeout.Token);
            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    return Failed(url, RemoteImageFailure.Failed);
                }

                var (bytes, complete) = await SafeHttp.ReadAsync(response.Content, cap, stopAtHeadEnd: false, timeout.Token);
                if (!complete)
                {
                    return Failed(url, RemoteImageFailure.TooLarge, limits.Image);
                }

                var header = bytes.AsSpan(0, Math.Min(bytes.Length, FileFormats.HeaderLength));
                return FileFormats.Detect(header) is { Kind: MediaKind.Image } format
                    ? new RemoteImageDownload(new RemoteImage(bytes, format, final), null)
                    : Failed(url, RemoteImageFailure.UnsupportedType);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failed(url, RemoteImageFailure.TimedOut);
        }
        catch (LinkFetchException exception)
        {
            return Failed(url, exception.Failure == LinkPreviewFailure.Blocked ? RemoteImageFailure.Blocked : RemoteImageFailure.Failed);
        }
        catch (HttpRequestException exception) when (SafeHttp.IsBlocked(exception))
        {
            return Failed(url, RemoteImageFailure.Blocked);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return Failed(url, RemoteImageFailure.Failed);
        }
    }

    private RemoteImageDownload Failed(Uri url, RemoteImageFailure failure, long limit = 0)
    {
        LogFailed(logger, url.IdnHost, failure);
        return RemoteImageDownload.Failed(failure, limit);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "No picture downloaded from {Host}: {Failure}.")]
    private static partial void LogFailed(ILogger logger, string host, RemoteImageFailure failure);
}
