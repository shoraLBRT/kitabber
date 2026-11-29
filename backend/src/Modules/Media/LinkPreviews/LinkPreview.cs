namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// The card of a link (E06-10, ADR-0138): only plain text and addresses checked by the server, never markup from the
/// page or from the provider.
/// </summary>
/// <param name="Url">The link, without its fragment.</param>
/// <param name="Host">The host of the link, for the card's caption.</param>
/// <param name="Title">The title: Open Graph, Twitter card, oEmbed or the page's <c>&lt;title&gt;</c>.</param>
/// <param name="Description">The description of the page.</param>
/// <param name="SiteName">The site's name.</param>
/// <param name="ImageUrl">The picture of the card, an absolute http(s) address on the third-party site.</param>
/// <param name="AuthorName">The author, given by an oEmbed provider.</param>
/// <param name="Provider">The provider of the allow list (<c>youtube</c>, <c>vimeo</c>, <c>x</c>), or null.</param>
/// <param name="EmbedUrl">
/// The player to put in an iframe, built by the server from the link for a video provider of the allow list
/// (YouTube without cookies, Vimeo without tracking); null for anything else.
/// </param>
public sealed record LinkPreview(
    string Url,
    string Host,
    string? Title,
    string? Description,
    string? SiteName,
    string? ImageUrl,
    string? AuthorName,
    string? Provider,
    string? EmbedUrl);

/// <summary>Why a link has no preview; the API gives one answer for all of them (ADR-0138).</summary>
public enum LinkPreviewFailure
{
    /// <summary>The link or a redirect names an address that is not public, or breaks the URL rules.</summary>
    Blocked,

    /// <summary>The reading took longer than the timeout.</summary>
    TimedOut,

    /// <summary>An oEmbed answer was longer than the cap.</summary>
    TooLarge,

    /// <summary>The answer was neither an HTML page nor, from an oEmbed provider, JSON.</summary>
    UnsupportedType,

    /// <summary>The connection failed, the status was not a success, or there were too many redirects.</summary>
    Failed,
}

/// <summary>The outcome of reading a link: a preview, or why there is none.</summary>
public sealed record LinkPreviewFetch(LinkPreview? Preview, LinkPreviewFailure? Failure)
{
    public static LinkPreviewFetch Of(LinkPreview preview) => new(preview, null);

    public static LinkPreviewFetch Failed(LinkPreviewFailure failure) => new(null, failure);
}

/// <summary>Reads a link for its preview (ADR-0138): over HTTP with the SSRF rules, or the fake for tests.</summary>
public interface ILinkPreviewFetcher
{
    /// <summary>Reads <paramref name="url"/>, already checked by <see cref="LinkUrls"/>.</summary>
    Task<LinkPreviewFetch> FetchAsync(Uri url, CancellationToken ct);
}
