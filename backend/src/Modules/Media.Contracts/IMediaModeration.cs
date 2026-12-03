namespace Platform.Modules.Media.Contracts;

/// <summary>
/// The image classifier scored an uploaded image at or above the threshold (E15-19, ADR-0187): the image is hidden
/// from every reader until a moderator decides. The Moderation module queues it for review.
/// </summary>
/// <param name="MediaId">The image.</param>
/// <param name="OwnerAccountId">The account that uploaded it.</param>
/// <param name="Score">The risk the classifier gave it, from 0 to 1.</param>
/// <param name="At">When it was held.</param>
public sealed record ImageHeld(Guid MediaId, Guid OwnerAccountId, double Score, DateTimeOffset At);

/// <summary>
/// The moderator's decision about an image the classifier held (E15-19, ADR-0187), called by the Moderation module's
/// review queue; the Media module implements it over its own tables.
/// </summary>
public interface IMediaModeration
{
    /// <summary>
    /// The image for the moderator, held or not: a <c>data:image/webp;base64,…</c> address of a copy re-encoded and
    /// scaled down, so the panel shows it under its own policy (images from itself and <c>data:</c> only), without a
    /// public link. <c>null</c> when there is none or it cannot be decoded.
    /// </summary>
    Task<string?> ReviewImageAsync(Guid mediaId, CancellationToken cancellationToken);

    /// <summary>Shows a held image again; anything else is left as it is.</summary>
    Task ApproveImageAsync(Guid mediaId, CancellationToken cancellationToken);

    /// <summary>
    /// Refuses a held image: it is never served or attached again and its original is removed from the storage.
    /// Anything else is left as it is.
    /// </summary>
    Task RejectImageAsync(Guid mediaId, CancellationToken cancellationToken);
}
