namespace Platform.Modules.Media.Contracts;

/// <summary>
/// The card of a link as the server read it (E05-13, ADR-0144): plain text from the page and the page's picture copied
/// into the storage as an image upload of the card's owner, so a reader never loads anything from the third-party site.
/// </summary>
/// <param name="Url">The link the card is for, without its fragment.</param>
/// <param name="Host">The host of the link, for the card's caption.</param>
/// <param name="Title">The title of the page, at most 300 characters.</param>
/// <param name="Description">The description of the page, at most 1000 characters.</param>
/// <param name="SiteName">The site's name, at most 200 characters.</param>
/// <param name="ImageMediaId">
/// The copied picture, an image upload of the owner; <c>null</c> when the page has none or it could not be copied.
/// </param>
public sealed record LinkCard(
    string Url, string Host, string? Title, string? Description, string? SiteName, Guid? ImageMediaId);

/// <summary>
/// The cards of links for other modules (E05-13, ADR-0144): the Posts module fills the link blocks of a post with what
/// the server reads, never with what the client sent.
/// </summary>
public interface ILinkCards
{
    /// <summary>
    /// The card of <paramref name="url"/> for <paramref name="ownerAccountId"/>: the one made for them before, or one
    /// read now (the preview of ADR-0138, the picture copied by <see cref="IMediaImports"/>) and kept. <c>null</c> when
    /// the link breaks the URL rules or has no preview: the link then stays a plain address.
    /// </summary>
    Task<LinkCard?> ResolveAsync(Guid ownerAccountId, Uri url, CancellationToken cancellationToken);
}
