using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Media.LinkPreviews;

namespace Platform.Modules.Media.LinkCards;

/// <summary>
/// The link cards of ADR-0144: a card the account already has is given as it is; otherwise the link is read through the
/// cache of previews (ADR-0138), the picture of the page is copied into the storage as the account's image upload
/// (ADR-0143) and the card is kept. A link without a preview is not kept, so the next save tries it again.
/// </summary>
public sealed class LinkCards(
    MediaDbContext db, LinkPreviewCache previews, LinkPreviewSettings settings, IMediaImports imports, TimeProvider time)
    : ILinkCards
{
    public async Task<LinkCard?> ResolveAsync(Guid ownerAccountId, Uri url, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (LinkUrls.Check(url, settings) is not { } link)
        {
            return null;
        }

        if (await FindAsync(ownerAccountId, link.AbsoluteUri, cancellationToken) is { } stored)
        {
            return stored;
        }

        if (await previews.GetAsync(link, cancellationToken) is not { } preview)
        {
            return null;
        }

        Guid? image = null;
        if (preview.ImageUrl is { } imageUrl && Uri.TryCreate(imageUrl, UriKind.Absolute, out var picture))
        {
            // A picture that cannot be copied leaves a card without one; the page's text is still worth showing.
            image = (await imports.ImportFromUrlAsync(ownerAccountId, picture, cancellationToken)).File?.Id;
        }

        var card = new StoredLinkCard
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            OwnerAccountId = ownerAccountId,
            Url = link.AbsoluteUri,
            Host = link.IdnHost,
            Title = preview.Title,
            Description = preview.Description,
            SiteName = preview.SiteName,
            ImageMediaId = image,
            CreatedAt = time.GetUtcNow(),
        };
        db.LinkCards.Add(card);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return card.ToCard();
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: MediaDbContext.LinkCardIndex,
        })
        {
            // A parallel save of the same link made the card first: that one is the card.
            db.Entry(card).State = EntityState.Detached;
            return await FindAsync(ownerAccountId, link.AbsoluteUri, cancellationToken)
                ?? throw new InvalidOperationException("The link card vanished right after it was made.");
        }
    }

    private async Task<LinkCard?> FindAsync(Guid ownerAccountId, string url, CancellationToken cancellationToken) =>
        (await db.LinkCards.AsNoTracking()
            .SingleOrDefaultAsync(c => c.OwnerAccountId == ownerAccountId && c.Url == url, cancellationToken))
        ?.ToCard();
}
