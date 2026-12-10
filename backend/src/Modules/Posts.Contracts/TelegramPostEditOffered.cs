namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// A post of the author's channel was edited in Telegram after the author had edited its copy on the platform (E19-11,
/// FR-TG-4, ADR-0254): the platform keeps the author's text and offers the channel's one instead of overwriting it.
/// Published through the outbox of the Posts module in the same transaction as the offer.
/// </summary>
/// <param name="PostId">The post of the platform.</param>
/// <param name="BlogId">Its blog.</param>
/// <param name="AuthorAccountId">The author the edit is offered to.</param>
/// <param name="OccurredAt">When the edit was offered.</param>
public sealed record TelegramPostEditOffered(Guid PostId, Guid BlogId, Guid AuthorAccountId, DateTimeOffset OccurredAt);

/// <summary>
/// The author applied or dismissed an offered edit of a channel's post (E19-11, ADR-0254), or a newer one replaced it:
/// its notification goes.
/// </summary>
/// <param name="PostId">The post of the platform.</param>
/// <param name="AuthorAccountId">The author the edit was offered to.</param>
/// <param name="OccurredAt">When the offer ended.</param>
public sealed record TelegramPostEditSettled(Guid PostId, Guid AuthorAccountId, DateTimeOffset OccurredAt);
