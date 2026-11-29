using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.LinkPreviews;

namespace Platform.Modules.Media.LinkCards;

/// <summary>
/// A link card made for one account (E05-13, ADR-0144): read once, then the same card every time the account saves a
/// post with the link, so an edit neither reads the third-party site again nor copies its picture once more, and a
/// site that went down later does not take the card away.
/// </summary>
public sealed class StoredLinkCard
{
    public Guid Id { get; init; }

    public Guid OwnerAccountId { get; init; }

    /// <summary>The link without its fragment, as <see cref="LinkUrls"/> gives it.</summary>
    public string Url { get; init; } = string.Empty;

    public string Host { get; init; } = string.Empty;

    public string? Title { get; init; }

    public string? Description { get; init; }

    public string? SiteName { get; init; }

    /// <summary>The copied picture, an image upload of the owner.</summary>
    public Guid? ImageMediaId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public LinkCard ToCard() => new(Url, Host, Title, Description, SiteName, ImageMediaId);
}
