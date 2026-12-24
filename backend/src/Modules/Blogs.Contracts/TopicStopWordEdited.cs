namespace Platform.Modules.Blogs.Contracts;

/// <summary>
/// An administrator added a word to the stop list of topic names and addresses or removed one (E15-12b, #544, ADR-0176):
/// an internal event of the platform, published through the outbox of the Blogs module in the same transaction as the
/// edit, so that the Moderation module writes it into the moderators' journal (ADR-0189).
/// </summary>
/// <param name="Word">The word, in the form it is compared in.</param>
/// <param name="ActorAccountId">The administrator.</param>
/// <param name="Note">What happened to it, in words: «добавлено» or «удалено».</param>
/// <param name="OccurredAt">When it was saved.</param>
public sealed record TopicStopWordEdited(string Word, Guid ActorAccountId, string Note, DateTimeOffset OccurredAt);
