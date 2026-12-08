using System.Text.Json.Nodes;
using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// The link cards of a post (E05-13, ADR-0144). The title, description, site and picture of a <c>link</c> block are
/// what the server read, never what the client sent: on every save each block is filled from the card the Media module
/// gives for the author and the link, and a link without one keeps only its address.
/// </summary>
public static class PostLinkCards
{
    /// <summary>
    /// The most link blocks one save fills (ADR-0144): each may cost a reading of a third-party site and a copy of its
    /// picture, so a document cannot make the server read hundreds of sites at once. The blocks after them stay plain
    /// addresses.
    /// </summary>
    public const int MaxCards = 20;

    /// <summary>
    /// Fills the link blocks of the cleaned <paramref name="document"/> for <paramref name="authorAccountId"/>, the post's
    /// author, and gives the pictures it put: they are the server's copies, not what the client named (ADR-0232).
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> FillAsync(
        JsonObject document, Guid authorAccountId, ILinkCards cards, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(cards);
        var pictures = new HashSet<Guid>();
        if (document["blocks"] is not JsonArray blocks)
        {
            return pictures;
        }

        var filled = 0;
        foreach (var block in blocks.OfType<JsonObject>())
        {
            if (block["type"]?.GetValue<string>() != "link" || block["data"] is not JsonObject data
                || data["url"]?.GetValue<string>() is not { } url)
            {
                continue;
            }

            var card = filled < MaxCards && Uri.TryCreate(url, UriKind.Absolute, out var link)
                ? await cards.ResolveAsync(authorAccountId, link, cancellationToken)
                : null;
            filled++;
            data["title"] = card?.Title ?? string.Empty;
            data["description"] = card?.Description ?? string.Empty;
            data["siteName"] = card?.SiteName ?? string.Empty;
            data["image"] = card?.ImageMediaId?.ToString("D") ?? string.Empty;
            if (card?.ImageMediaId is { } picture)
            {
                pictures.Add(picture);
            }
        }

        return pictures;
    }
}
