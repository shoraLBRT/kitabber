using Microsoft.EntityFrameworkCore;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.Email;

namespace Platform.Modules.Identity.Access;

/// <summary>The accounts for the admin panel's users (E15-11, ADR-0174), without their personal data.</summary>
internal sealed class AccountDirectory(IdentityDbContext db, AccountRoles roles) : IAccountDirectory
{
    /// <summary>The most accounts one page reads.</summary>
    public const int MaxPage = 100;

    public async Task<IReadOnlyList<AccountRecord>> FindAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return [];
        }

        var accounts = await db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync(cancellationToken);
        return await RecordsAsync(accounts, cancellationToken);
    }

    public async Task<IReadOnlyList<AccountRecord>> PageAsync(Guid? before, int size, CancellationToken cancellationToken)
    {
        var query = db.Accounts.AsNoTracking();
        if (before is { } id)
        {
            query = query.Where(a => a.Id < id);
        }

        var accounts = await query.OrderByDescending(a => a.Id)
            .Take(Math.Clamp(size, 1, MaxPage + 1))
            .ToListAsync(cancellationToken);
        return await RecordsAsync(accounts, cancellationToken);
    }

    public async Task<Guid?> FindByEmailAsync(string email, CancellationToken cancellationToken)
    {
        if (EmailAddresses.Normalize(email) is not { } normalized)
        {
            return null;
        }

        return await db.Accounts.Where(a => a.NormalizedEmail == normalized)
            .Select(a => (Guid?)a.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AccountRoleChange>> RoleHistoryAsync(
        Guid accountId, int limit, CancellationToken cancellationToken) =>
    [
        .. (await roles.AuditAsync(accountId, limit, cancellationToken))
            .Select(e => new AccountRoleChange(e.Id, e.At, e.ActorAccountId, e.Role, e.Action, e.Source)),
    ];

    private async Task<IReadOnlyList<AccountRecord>> RecordsAsync(List<Account> accounts, CancellationToken cancellationToken)
    {
        var ids = accounts.Select(a => a.Id).ToList();
        var granted = await db.AccountRoles.AsNoTracking()
            .Where(r => ids.Contains(r.AccountId))
            .Select(r => new { r.AccountId, r.Role })
            .ToListAsync(cancellationToken);
        return
        [
            .. accounts.Select(a => new AccountRecord(
                a.Id,
                a.CreatedAt,
                a.IsPendingRegistration ? AccountStatuses.Pending : AccountStatuses.Active,
                [.. granted.Where(r => r.AccountId == a.Id).Select(r => r.Role).OrderBy(Roles.RankOf)])),
        ];
    }
}
