using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media.UrlImports;

/// <summary>The result of <see cref="MediaImports.ImportAsync"/>: the saved file, or why there is none.</summary>
/// <param name="Limit">The image limit in bytes, for the message of <see cref="MediaImportFailure.TooLarge"/>.</param>
public sealed record UrlImportResult(MediaFile? File, MediaImportFailure? Failure, long Limit = 0);

/// <summary>
/// The upload by link (E06-09, ADR-0143): the picture is downloaded by <see cref="RemoteImageDownloader"/>, then goes
/// through <see cref="MediaUploads"/> exactly like a file sent from the device — the same rules, storage key, record,
/// owner and preview. The name is the last segment of the address when its extension fits the format.
/// </summary>
public sealed class MediaImports(RemoteImageDownloader downloader, MediaUploads uploads) : IMediaImports
{
    public async Task<UrlImportResult> ImportAsync(Guid ownerAccountId, Uri url, CancellationToken cancellationToken)
    {
        var download = await downloader.DownloadAsync(url, cancellationToken);
        if (download.Image is not { } image)
        {
            return new UrlImportResult(null, FailureOf(download.Failure), download.Limit);
        }

        await using var content = new MemoryStream(image.Bytes, writable: false);
        var result = await uploads.UploadAsync(
            ownerAccountId, NameOf(image), content, image.Bytes.Length, cancellationToken);
        return result.File is { } file
            ? new UrlImportResult(file, null)
            : new UrlImportResult(
                null,
                result.Check.Refusal == UploadRefusal.TooLarge ? MediaImportFailure.TooLarge : MediaImportFailure.UnsupportedType,
                result.Check.Limit);
    }

    public async Task<MediaImport> ImportFromUrlAsync(Guid ownerAccountId, Uri url, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        var result = await ImportAsync(ownerAccountId, url, cancellationToken);
        return result.File is { } file
            ? new MediaImport(
                new MediaFileSummary(file.Id, file.OwnerAccountId, (MediaFileKind)(int)file.Kind, file.ContentType, file.FileName, file.Size), null)
            : new MediaImport(null, result.Failure);
    }

    private static MediaImportFailure FailureOf(RemoteImageFailure? failure) => failure switch
    {
        RemoteImageFailure.UnsupportedType => MediaImportFailure.UnsupportedType,
        RemoteImageFailure.TooLarge => MediaImportFailure.TooLarge,
        _ => MediaImportFailure.Unavailable,
    };

    // "cat.png" of https://site/pictures/cat.png; nothing when the segment is empty or names another format.
    private static string? NameOf(RemoteImage image)
    {
        var segment = Uri.UnescapeDataString(image.Url.Segments[^1]).Trim('/');
        var extension = Path.GetExtension(segment);
        return segment.Length == 0 || segment.IndexOfAny(['\\', '\0']) >= 0
            || (extension.Length > 1 && !FileFormats.HasExtension(image.Format, extension))
            ? null
            : segment;
    }
}
