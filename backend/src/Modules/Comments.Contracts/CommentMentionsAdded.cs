namespace Platform.Modules.Comments.Contracts;

/// <summary>
/// The author changed a comment and mentioned people it did not mention before (E09-11, ADR-0165): an internal event of
/// the platform, published through the outbox of the Comments module in the same transaction as the change. A new
/// comment tells its mentions in <see cref="CommentPosted"/>; this one carries only the people the edit added.
/// </summary>
/// <param name="CommentId">The changed comment.</param>
/// <param name="PostId">The post it is under.</param>
/// <param name="AuthorAccountId">The author of the comment.</param>
/// <param name="MentionedAccountIds">
/// The owners of the personal blogs the edit mentions anew, without the author and the people the author blocked.
/// </param>
/// <param name="OccurredAt">When the comment was changed.</param>
public sealed record CommentMentionsAdded(
    Guid CommentId,
    Guid PostId,
    Guid AuthorAccountId,
    IReadOnlyList<Guid> MentionedAccountIds,
    DateTimeOffset OccurredAt);
