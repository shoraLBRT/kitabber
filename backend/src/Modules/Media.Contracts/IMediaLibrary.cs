namespace Platform.Modules.Media.Contracts;

/// <summary>What an uploaded file is, as other modules see it (ADR-0030).</summary>
public enum MediaFileKind
{
    Image = 1,
    Video = 2,
    Audio = 3,

    /// <summary>An attached file that is neither an image, a video nor audio.</summary>
    File = 4,
}

/// <summary>An uploaded file as other modules see it; the storage key never leaves the Media module.</summary>
/// <param name="Id">The file's identifier, as <c>POST /api/v1/media</c> returned it.</param>
/// <param name="OwnerAccountId">The account that uploaded it.</param>
/// <param name="Kind">Its kind, recognised by content.</param>
/// <param name="ContentType">Its MIME type, recognised by content.</param>
/// <param name="FileName">The name it had on the uploader's device, without a path, or <c>null</c>.</param>
/// <param name="Size">Its size in bytes.</param>
public sealed record MediaFileSummary(
    Guid Id, Guid OwnerAccountId, MediaFileKind Kind, string ContentType, string? FileName = null, long Size = 0);

/// <summary>
/// The uploaded files other modules may ask about (ADR-0034): the Media module implements it over its own tables, so
/// the caller never reads the schema <c>media</c>.
/// </summary>
public interface IMediaLibrary
{
    /// <summary>
    /// The file <paramref name="mediaId"/>, or <c>null</c> when there is none or the antivirus found it infected (ADR-0182).
    /// </summary>
    Task<MediaFileSummary?> FindAsync(Guid mediaId, CancellationToken cancellationToken);

    /// <summary>
    /// Signed delivery links (ADR-0037) of the images among <paramref name="mediaIds"/> in <paramref name="variant"/>;
    /// an identifier that is not an uploaded image has no entry. A link does not expire: the file behind it never
    /// changes, so browsers and the CDN keep the answer for a year.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, Uri>> ImageUrlsAsync(
        IReadOnlyCollection<Guid> mediaIds, ImageVariant variant, CancellationToken cancellationToken);

    /// <summary>
    /// The sources of a responsive picture (ADR-0040): for each image among <paramref name="mediaIds"/>, a signed link
    /// in every one of <paramref name="variants"/>, in their order, with the width each asks for, so the page offers
    /// them to the browser as a <c>srcset</c>. An identifier that is not an uploaded image has no entry.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<ImageSource>>> ImageSourcesAsync(
        IReadOnlyCollection<Guid> mediaIds, IReadOnlyList<ImageVariant> variants, CancellationToken cancellationToken);

    /// <summary>
    /// What the page shows in place of each image among <paramref name="mediaIds"/> until it loads (E06-03,
    /// ADR-0067); an identifier that is not an uploaded image, or an image without a preview, has no entry.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ImagePreview>> ImagePreviewsAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken);

    /// <summary>
    /// The looping videos of the animated GIFs among <paramref name="mediaIds"/> (E06-08, ADR-0164); an image without a
    /// ready video (a still picture, a GIF still converting or left an image) has no entry.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ImageLoop>> ImageLoopsAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken);
}

/// <summary>
/// The looping video an animated GIF is shown as (E06-08, ADR-0164): short, muted, played in a loop over the picture's
/// first frame; the GIF stays the image of every place that cannot play it.
/// </summary>
/// <param name="Mp4Url">The H.264 MP4, which every browser plays: a path of this API.</param>
/// <param name="WebmUrl">The smaller VP9 WebM, offered first; <c>null</c> when it came out no smaller than the GIF.</param>
public sealed record ImageLoop(string Mp4Url, string? WebmUrl);

/// <summary>
/// The stand-in of an image until the picture arrives (E06-03, ADR-0067), computed at upload and kept with the file:
/// the page fills the reserved box with the colour and draws the tiny picture over it, stretched and blurred.
/// </summary>
/// <param name="Color">The dominant colour, <c>#rrggbb</c>.</param>
/// <param name="Image">The whole picture at most 16 pixels on its longer side, as a <c>data:image/webp;base64,…</c> link.</param>
public sealed record ImagePreview(string Color, string Image)
{
    /// <summary>The preview of a tiny WebP <paramref name="webp"/> with the dominant colour <paramref name="color"/>.</summary>
    public static ImagePreview FromWebP(string color, byte[] webp) =>
        new(color, "data:image/webp;base64," + Convert.ToBase64String(webp));
}

/// <summary>
/// One candidate of a responsive picture (ADR-0040): a signed link and the width in pixels it asks for, the <c>w</c>
/// descriptor of a <c>srcset</c>. A smaller original is never enlarged, so the delivered file may be narrower.
/// </summary>
/// <param name="Url">The signed delivery link (ADR-0037).</param>
/// <param name="Width">The width the link asks for, in pixels.</param>
public sealed record ImageSource(Uri Url, int Width);

/// <summary>The format an image is delivered in (ADR-0037): a modern one whatever the original was, JPEG only for link previews (ADR-0150).</summary>
public enum ImageFormat
{
    WebP = 1,
    Avif = 2,

    /// <summary>Only for the preview of a link (Open Graph, ADR-0150), which not every reader of links takes in WebP.</summary>
    Jpeg = 3,
}

/// <summary>
/// One delivered size and format of an image (ADR-0037). With a <see cref="Height"/> the picture is cut to exactly
/// <see cref="Width"/> by <see cref="Height"/> around its centre (an avatar, a cover); without one it is scaled to the
/// width and keeps its proportions. A picture is never enlarged beyond its original.
/// </summary>
/// <param name="Width">The width in pixels, from 1 to <see cref="MaxSide"/>.</param>
/// <param name="Height">The height in pixels, from 1 to <see cref="MaxSide"/>, or <c>null</c> to keep the proportions.</param>
/// <param name="Format">The format of the delivered file.</param>
public sealed record ImageVariant(int Width, int? Height, ImageFormat Format)
{
    /// <summary>The longest side a variant may ask for.</summary>
    public const int MaxSide = 4096;

    /// <summary>A square of <paramref name="side"/> pixels cut around the centre.</summary>
    public static ImageVariant Square(int side, ImageFormat format) => new(side, side, format);

    /// <summary>The whole picture scaled to <paramref name="width"/> pixels wide.</summary>
    public static ImageVariant ToWidth(int width, ImageFormat format) => new(width, null, format);
}
