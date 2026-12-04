namespace Platform.Modules.Reactions.Contracts;

/// <summary>
/// An administrator changed an entry of the directory of reactions (E15-12, E15-13, ADR-0189): an internal event of the
/// platform, published through the outbox of the Reactions module in the same transaction as the edit, so that the
/// Moderation module writes it into the moderators' journal. A save that changes nothing is not announced.
/// </summary>
/// <param name="Code">The reaction, such as <c>like</c>.</param>
/// <param name="ActorAccountId">The administrator.</param>
/// <param name="Note">What changed, in words: «название «Ура» → «Класс», место 2 → 3, выключена».</param>
/// <param name="OccurredAt">When it was saved.</param>
public sealed record ReactionSetEdited(string Code, Guid ActorAccountId, string Note, DateTimeOffset OccurredAt);
