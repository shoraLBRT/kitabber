namespace Platform.Modules.Comments.Contracts;

/// <summary>
/// What the Moderation module does to a comment the antispam held (E15-08, ADR-0172): the Comments module implements it
/// over its own tables. A held comment is hidden from every read until a moderator decides; who may decide is the
/// Moderation module's check. Each method changes nothing and answers <c>false</c> when the comment is not held.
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
}
