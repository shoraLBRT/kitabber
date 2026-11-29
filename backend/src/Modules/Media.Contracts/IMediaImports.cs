namespace Platform.Modules.Media.Contracts;

/// <summary>Why a picture at a link was not copied into the storage (E06-09, ADR-0143).</summary>
public enum MediaImportFailure
{
    /// <summary>
    /// The link could not be read: it breaks the URL rules, it or a redirect points inside the network, the site does
    /// not answer, answers with an error or too slowly. One reason for all of them, so nothing about the network behind
    /// the server leaks.
    /// </summary>
    Unavailable = 1,

    /// <summary>What the link gives is not a JPEG, PNG, WebP or GIF picture, judged by its bytes.</summary>
    UnsupportedType = 2,

    /// <summary>The picture is larger than the limit of an image upload.</summary>
    TooLarge = 3,
}

/// <summary>The outcome of <see cref="IMediaImports.ImportFromUrlAsync"/>: the new file, or why there is none.</summary>
/// <param name="File">The copied picture, an uploaded image of the owner like any other; <c>null</c> on a failure.</param>
/// <param name="Failure">Why nothing was copied; <c>null</c> on success.</param>
public sealed record MediaImport(MediaFileSummary? File, MediaImportFailure? Failure);

/// <summary>
/// Copying a picture from a link into the storage (E06-09, ADR-0143) for other modules — the link card (E05-13) copies
/// the preview image of a link this way. The link is read under the SSRF rules of ADR-0138.
/// </summary>
public interface IMediaImports
{
    /// <summary>
    /// Downloads the picture at <paramref name="url"/> and stores it as an image upload of
    /// <paramref name="ownerAccountId"/>, with the same type and size checks as <c>POST /api/v1/media</c>.
    /// </summary>
    Task<MediaImport> ImportFromUrlAsync(Guid ownerAccountId, Uri url, CancellationToken cancellationToken);
}
