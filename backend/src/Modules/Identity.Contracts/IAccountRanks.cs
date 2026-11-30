namespace Platform.Modules.Identity.Contracts;

/// <summary>
/// The place of an account on the ladder of roles (ADR-0168), for a module that must not act on an account of a rank as
/// high as the actor's: a moderator does not ban a moderator (E15-05, ADR-0171). Read from the database every time.
/// </summary>
public interface IAccountRanks
{
    /// <summary>The account's highest rank (<see cref="Roles.RankOf"/>); <c>null</c> when there is no such account.</summary>
    Task<int?> RankAsync(Guid accountId, CancellationToken cancellationToken);
}
