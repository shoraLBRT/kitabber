namespace Platform.Modules.Identity.Contracts;

/// <summary>What the staff may know of an account without its personal data (E15-11, ADR-0174).</summary>
/// <param name="Id">The account.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="Status">
/// <c>active</c>, or <c>pending</c> while a registration by email waits for its confirmation (<see cref="AccountStatuses"/>).
/// </param>
/// <param name="Roles">The platform roles granted to it, lowest first; empty for a user.</param>
public sealed record AccountRecord(Guid Id, DateTimeOffset CreatedAt, string Status, IReadOnlyList<string> Roles);

/// <summary>The statuses of <see cref="AccountRecord.Status"/>.</summary>
public static class AccountStatuses
{
    public const string Active = "active";
    public const string Pending = "pending";
}

/// <summary>A line of the role journal of one account (ADR-0168), as the user card shows it.</summary>
/// <param name="Id">The line's number.</param>
/// <param name="At">When the role was changed.</param>
/// <param name="ActorAccountId">The admin who changed it; <c>null</c> for the migrator's command.</param>
/// <param name="Role">The role.</param>
/// <param name="Action"><c>granted</c> or <c>revoked</c>.</param>
/// <param name="Source"><c>api</c> or <c>command</c>.</param>
public sealed record AccountRoleChange(
    long Id, DateTimeOffset At, Guid? ActorAccountId, string Role, string Action, string Source);

/// <summary>
/// The accounts other modules may ask about for the admin panel's users (E15-11, ADR-0174): the Identity module answers
/// over its own tables. Nothing here gives personal data away: an email is only matched, never returned.
/// </summary>
public interface IAccountDirectory
{
    /// <summary>The accounts <paramref name="ids"/> that exist, in no particular order.</summary>
    Task<IReadOnlyList<AccountRecord>> FindAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The newest accounts first, older than <paramref name="before"/> when it is given.</summary>
    Task<IReadOnlyList<AccountRecord>> PageAsync(Guid? before, int size, CancellationToken cancellationToken);

    /// <summary>The account with this email (any case); <c>null</c> when there is none.</summary>
    Task<Guid?> FindByEmailAsync(string email, CancellationToken cancellationToken);

    /// <summary>The newest lines of the role journal of the account.</summary>
    Task<IReadOnlyList<AccountRoleChange>> RoleHistoryAsync(Guid accountId, int limit, CancellationToken cancellationToken);
}
