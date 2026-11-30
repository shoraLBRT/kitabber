namespace Platform.Modules.Comments.Contracts;

/// <summary>
/// The post's author deleted a comment under their post together with every reply under it (E09-13, ADR-0184): an
/// internal event of the platform, published through the outbox of the Comments module in the same transaction as the
/// deletion. The Moderation module writes it into the moderators' journal; the Notifications module tells the authors
/// of the deleted comments.
/// </summary>
/// <param name="CommentId">The comment whose thread went; it is gone, as are its replies.</param>
/// <param name="PostId">The post it was under.</param>
/// <param name="PostAuthorAccountId">The post's author, who deleted the thread.</param>
/// <param name="AuthorAccountIds">
/// The authors of the deleted comments, each once, without the post's author: guest comments and stubs have none.
/// </param>
/// <param name="Count">How many comments went, the stubs aside.</param>
/// <param name="OccurredAt">When the thread was deleted.</param>
public sealed record CommentThreadDeleted(
    Guid CommentId,
    Guid PostId,
    Guid PostAuthorAccountId,
    IReadOnlyList<Guid> AuthorAccountIds,
    int Count,
    DateTimeOffset OccurredAt);
