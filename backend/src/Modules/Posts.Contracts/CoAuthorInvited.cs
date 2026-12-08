namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// The author of a published post invited a person to be its co-author (E07-13, ADR-0232): an internal event of the
/// platform, published through the outbox of the Posts module in the same transaction as the invitation. The
/// Notifications module tells the invited person, who accepts or declines on the post's page.
/// </summary>
/// <param name="PostId">The post.</param>
/// <param name="AuthorAccountId">Its author, who invites.</param>
/// <param name="InvitedAccountId">The person invited.</param>
/// <param name="OccurredAt">When the invitation was made.</param>
public sealed record CoAuthorInvited(
    Guid PostId, Guid AuthorAccountId, Guid InvitedAccountId, DateTimeOffset OccurredAt);
