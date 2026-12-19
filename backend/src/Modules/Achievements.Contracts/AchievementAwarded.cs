namespace Platform.Modules.Achievements.Contracts;

/// <summary>
/// A person earned an achievement (E16-14c, ADR-0260): an internal event of the platform, published through the outbox of
/// the Achievements module in the same transaction as the award, so an award is announced once. The Notifications module
/// tells the person.
/// </summary>
/// <param name="AccountId">Who earned it.</param>
/// <param name="Key">The rule, such as <c>first-post</c>.</param>
/// <param name="Title">The name of the achievement when it was given; a later rename is not announced.</param>
/// <param name="OccurredAt">The moment of the contribution that earned it.</param>
public sealed record AchievementAwarded(Guid AccountId, string Key, string Title, DateTimeOffset OccurredAt);
