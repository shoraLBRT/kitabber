namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// A published post mentions blogs (E05-21, ADR-0148): an internal event of the platform, published through the outbox
/// of the Posts module in the same transaction as the publishing (every blog the post mentions) or as an edit of the
/// published post (only the blogs the edit mentions anew). At most the first 20 mentioned blogs of a post are named.
/// The Notifications module tells the owners of the personal blogs among them.
/// </summary>
/// <param name="PostId">The post.</param>
/// <param name="AuthorAccountId">Its author.</param>
/// <param name="MentionedBlogIds">The blogs mentioned, each once, in the order of the text.</param>
/// <param name="OccurredAt">When the post was published or edited.</param>
public sealed record PostMentioned(
    Guid PostId, Guid AuthorAccountId, IReadOnlyList<Guid> MentionedBlogIds, DateTimeOffset OccurredAt);
