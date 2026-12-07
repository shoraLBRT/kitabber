namespace Platform.Modules.Media.Contracts;

/// <summary>Whether a picture of a private message can be shown (E13-04, ADR-0215).</summary>
public enum PrivateImageState
{
    /// <summary>It is shown to those who may read the message.</summary>
    Shown = 1,

    /// <summary>The check for explicit content holds it for a moderator (ADR-0187): no one sees it until they decide.</summary>
    Held = 2,

    /// <summary>The antivirus found it infected or a moderator rejected it: its bytes are gone for good.</summary>
    Removed = 3,
}

/// <summary>A picture uploaded for a private message (E13-04, ADR-0215), without its bytes.</summary>
/// <param name="Id">The file, as <c>POST /api/v1/media/private</c> returned it.</param>
/// <param name="OwnerAccountId">The account that uploaded it.</param>
/// <param name="Width">Its width in pixels.</param>
/// <param name="Height">Its height in pixels.</param>
/// <param name="State">Whether it can be shown.</param>
/// <param name="Preview">What stands in its place until it loads (ADR-0067); <c>null</c> unless it is shown.</param>
public sealed record PrivateImage(
    Guid Id, Guid OwnerAccountId, int Width, int Height, PrivateImageState State, ImagePreview? Preview);

/// <summary>The bytes of a private picture. Dispose the stream.</summary>
/// <param name="Content">The bytes, seekable.</param>
/// <param name="ContentType">Their MIME type.</param>
public sealed record PrivateImageContent(Stream Content, string ContentType);

/// <summary>
/// The pictures of private messages (E13-04, ADR-0215). They are outside <see cref="IMediaLibrary"/>: no public link is
/// ever signed for one. The Media module does not know who may see a picture, so the module that keeps the message
/// checks the reader before it asks for the bytes.
/// </summary>
public interface IPrivateImages
{
    /// <summary>The private pictures among <paramref name="mediaIds"/>; any other identifier has no entry.</summary>
    Task<IReadOnlyDictionary<Guid, PrivateImage>> FindAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken);

    /// <summary>
    /// The bytes of the private picture <paramref name="mediaId"/>, or <c>null</c> when there is none or it is not
    /// <see cref="PrivateImageState.Shown"/>. The caller has checked that the reader may see it.
    /// </summary>
    Task<PrivateImageContent?> OpenAsync(Guid mediaId, CancellationToken cancellationToken);
}
