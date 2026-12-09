namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// The author answered a proposal of a channel's post (E19-10, FR-TG-4, ADR-0243): published its draft — from the
/// notification or from the editor — or skipped it, which deletes the draft. The offer is over, so its notification goes.
/// Published through the outbox of the Posts module in the same transaction as the post.
/// </summary>
/// <param name="PostId">The draft the proposal was made of.</param>
/// <param name="AuthorAccountId">The author the proposal was made to.</param>
/// <param name="Published">Whether the post was published; <c>false</c> when the author skipped it.</param>
/// <param name="OccurredAt">When the author answered.</param>
public sealed record TelegramPostProposalSettled(Guid PostId, Guid AuthorAccountId, bool Published, DateTimeOffset OccurredAt);
