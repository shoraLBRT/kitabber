namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// A post written in reply to another one was first published (E07-10, ADR-0163): an internal event of the platform,
/// published through the outbox of the Posts module in the same transaction as the publishing. Taking the reply off
/// and publishing it again does not publish it twice. It carries everyone it concerns, so the Notifications module
/// tells the original's author without asking the Posts module from the worker (ADR-0092).
/// </summary>
/// <param name="ReplyId">The reply: a post of its own.</param>
/// <param name="PostId">The original post it replies to.</param>
/// <param name="PostAuthorAccountId">The author of the original.</param>
/// <param name="ReplierAccountId">The author of the reply.</param>
/// <param name="OccurredAt">When the reply was first published.</param>
public sealed record PostReplied(
    Guid ReplyId,
    Guid PostId,
    Guid PostAuthorAccountId,
    Guid ReplierAccountId,
    DateTimeOffset OccurredAt);
