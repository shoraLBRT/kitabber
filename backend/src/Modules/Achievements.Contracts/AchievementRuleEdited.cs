namespace Platform.Modules.Achievements.Contracts;

/// <summary>
/// An administrator added or changed a rule of an achievement (E16-14b, ADR-0260): an internal event of the platform,
/// published through the outbox of the Achievements module in the same transaction as the edit, so that the Moderation
/// module writes it into the moderators' journal (ADR-0189). A save that changes nothing is not announced.
/// </summary>
/// <param name="Key">The rule, such as <c>first-post</c>.</param>
/// <param name="ActorAccountId">The administrator.</param>
/// <param name="Note">What changed, in words: «порог 10 → 20, выключена».</param>
/// <param name="OccurredAt">When it was saved.</param>
public sealed record AchievementRuleEdited(string Key, Guid ActorAccountId, string Note, DateTimeOffset OccurredAt);
