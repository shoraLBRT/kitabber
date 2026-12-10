namespace Platform.Modules.Comments.Contracts;

/// <summary>
/// What the Moderation module does to a comment the antispam held (E15-08, ADR-0172) and the sanctions a moderator puts
/// on comments (E15-04b, ADR-0225): the Comments module implements it
/// over its own tables. A held comment is hidden from every read until a moderator decides; who may decide is the
/// Moderation module's check. Each change changes nothing and answers <c>false</c> when it does not apply.
/// </summary>
public interface ICommentModeration
{
    /// <summary>
    /// Shows the held comment. A comment held when it was written is announced now (<see cref="CommentPosted"/>), as it
    /// would have been then; one held after an edit was announced when it was written.
    /// </summary>
    Task<bool> ApproveAsync(Guid commentId, CancellationToken cancellationToken);

    /// <summary>Deletes the held comment softly: it stays hidden; the queue item keeps its excerpt for the record.</summary>
    Task<bool> RejectAsync(Guid commentId, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a comment the antispam only flagged (#540, ADR-0181), visible and perhaps with replies, as its author
    /// would: one with replies stays as their stub, one without is removed. A held one is deleted as by
    /// <see cref="RejectAsync"/>. Answers <c>false</c> when the comment is gone or deleted already.
    /// </summary>
    Task<bool> DeleteAsync(Guid commentId, CancellationToken cancellationToken);

    /// <summary>
    /// The comments as a moderator sees them, those a sanction or the antispam hides too; one that is gone is not there.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ModeratedComment>> ReadAsync(
        IReadOnlyCollection<Guid> commentIds, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the comment for every read, as its author would (the sanction <c>comment_deletion</c>, E15-04b, ADR-0225),
    /// and keeps what it was. <c>false</c> when it is gone, deleted or held.
    /// </summary>
    Task<bool> TakeDownAsync(Guid commentId, CancellationToken cancellationToken);

    /// <summary>
    /// Undoes <see cref="TakeDownAsync"/>: the text, the attachments, the place and the pin are as they were. <c>false</c>
    /// when there is nothing to give back: the comment is gone, or its author deleted it for good with the account.
    /// </summary>
    Task<bool> GiveBackAsync(Guid commentId, CancellationToken cancellationToken);

    /// <summary>
    /// Hides the comment with every reply under it from every read (the sanction <c>comment_thread_hiding</c>, ADR-0225).
    /// <c>false</c> when it is gone, deleted or held, or its thread is hidden already.
    /// </summary>
    Task<bool> HideThreadAsync(Guid commentId, CancellationToken cancellationToken);

    /// <summary>
    /// Undoes <see cref="HideThreadAsync"/>; what another hidden thread holds stays hidden. <c>false</c> when nothing came
    /// back.
    /// </summary>
    Task<bool> ShowThreadAsync(Guid commentId, CancellationToken cancellationToken);

    /// <summary>
    /// Erases a guest comment on its author's request (E19-18, ADR-0256): its text, name and links are gone for good, and
    /// only a mark with the number of the message is left, so the bridge never carries it over again. Its replies stay,
    /// under a stub. Erasing it again changes nothing and answers <see cref="GuestErasure.AlreadyErased"/>.
    /// </summary>
    Task<GuestErasure> EraseGuestAsync(Guid commentId, CancellationToken cancellationToken);
}

/// <summary>What became of a request to erase a guest comment (E19-18, ADR-0256).</summary>
public enum GuestErasure
{
    /// <summary>The comment is erased now.</summary>
    Erased,

    /// <summary>It was erased already: nothing changed.</summary>
    AlreadyErased,

    /// <summary>There is no such comment.</summary>
    NotFound,

    /// <summary>The comment is a native one: its author deletes it, or a moderator with a sanction.</summary>
    NotGuest,
}

/// <summary>A comment as a moderator sees it (E15-04b, ADR-0225).</summary>
/// <param name="Id">The comment.</param>
/// <param name="PostId">The post it is under.</param>
/// <param name="AuthorAccountId">Its author; <c>null</c> for a guest comment.</param>
/// <param name="Text">Its text as plain text, also while a sanction keeps it from the readers; empty once deleted for good.</param>
/// <param name="Deleted">It was deleted for good, not by a sanction.</param>
/// <param name="Held">The antispam holds it: the review queue decides it, not a sanction.</param>
public sealed record ModeratedComment(
    Guid Id, Guid PostId, Guid? AuthorAccountId, string Text, bool Deleted, bool Held);
