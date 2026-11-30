using Microsoft.EntityFrameworkCore;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.Email;

namespace Platform.Modules.Identity.Access;

/// <summary>The result of granting or revoking a role.</summary>
public enum RoleChangeOutcome
{
    Changed,
    Unchanged,
    AccountNotFound,
    UnknownRole,
    LastAdmin,
}

/// <summary>A holder of a platform role.</summary>
public sealed record RoleHolderView(Guid AccountId, string Role, DateTimeOffset GrantedAt);

/// <summary>A line of the role journal, as the admin API and the command show it.</summary>
public sealed record RoleAuditView(
    long Id, DateTimeOffset At, Guid? ActorAccountId, Guid AccountId, string Role, string Action, string Source);

/// <summary>
/// The platform roles of accounts (ADR-0168): read on every privileged request, granted and revoked by the migrator's
/// command and the admin API. Every real change writes a line of the journal in the same save; a grant of a role the
/// account has, or a revoke of one it has not, changes nothing and writes nothing. The last admin is never revoked,
/// so the platform always has someone who can grant roles.
/// </summary>
public sealed class AccountRoles(IdentityDbContext db, TimeProvider time)
{
    /// <summary>The most lines of the journal one request returns.</summary>
    public const int MaxAuditLines = 200;

    // One change of roles at a time: the «last admin» check and the change are atomic across instances.
    private const long _lockKey = 0x726F6C6573; // "roles"

    /// <summary>The roles of the account, lowest first; empty for an ordinary user or a missing account.</summary>
    public async Task<IReadOnlyList<string>> OfAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var roles = await db.AccountRoles.AsNoTracking()
            .Where(r => r.AccountId == accountId)
            .Select(r => r.Role)
            .ToListAsync(cancellationToken);
        return [.. roles.OrderBy(Roles.RankOf)];
    }

    /// <summary>The highest rank the account has: its granted roles, or a user's when it has none.</summary>
    public async Task<int> RankAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var roles = await OfAsync(accountId, cancellationToken);
        return roles.Count == 0 ? Roles.RankOf(Roles.User) : Roles.RankOf(roles[^1]);
    }

    /// <summary>Every holder of a platform role, by role from the highest, then by the time granted.</summary>
    public async Task<IReadOnlyList<RoleHolderView>> HoldersAsync(CancellationToken cancellationToken)
    {
        var rows = await db.AccountRoles.AsNoTracking().ToListAsync(cancellationToken);
        return
        [
            .. rows.OrderByDescending(r => Roles.RankOf(r.Role))
                .ThenBy(r => r.GrantedAt)
                .Select(r => new RoleHolderView(r.AccountId, r.Role, r.GrantedAt)),
        ];
    }

    /// <summary>The newest lines of the journal, of one account or of all.</summary>
    public async Task<IReadOnlyList<RoleAuditView>> AuditAsync(Guid? accountId, int limit, CancellationToken cancellationToken)
    {
        var query = db.RoleAudit.AsNoTracking();
        if (accountId is { } id)
        {
            query = query.Where(e => e.AccountId == id);
        }

        var rows = await query.OrderByDescending(e => e.Id)
            .Take(Math.Clamp(limit, 1, MaxAuditLines))
            .ToListAsync(cancellationToken);
        return
        [
            .. rows.Select(e => new RoleAuditView(e.Id, e.At, e.ActorAccountId, e.AccountId, e.Role,
                e.Action == RoleAuditAction.Granted ? "granted" : "revoked",
                e.Source == RoleAuditSource.Api ? "api" : "command")),
        ];
    }

    /// <summary>The account named by its id or its email (any case); null when there is none.</summary>
    public async Task<Guid?> FindAccountAsync(string idOrEmail, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(idOrEmail);
        if (Guid.TryParse(idOrEmail, out var id))
        {
            return await db.Accounts.AnyAsync(a => a.Id == id, cancellationToken) ? id : null;
        }

        var normalized = EmailAddresses.Normalize(idOrEmail);
        if (normalized is null)
        {
            return null;
        }

        return await db.Accounts.Where(a => a.NormalizedEmail == normalized)
            .Select(a => (Guid?)a.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public Task<RoleChangeOutcome> GrantAsync(Guid accountId, string role, RoleChange change, CancellationToken cancellationToken) =>
        ChangeAsync(accountId, role, change, RoleAuditAction.Granted, cancellationToken);

    public Task<RoleChangeOutcome> RevokeAsync(Guid accountId, string role, RoleChange change, CancellationToken cancellationToken) =>
        ChangeAsync(accountId, role, change, RoleAuditAction.Revoked, cancellationToken);

    private async Task<RoleChangeOutcome> ChangeAsync(
        Guid accountId, string role, RoleChange change, RoleAuditAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!Roles.IsAssignable(role))
        {
            return RoleChangeOutcome.UnknownRole;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({_lockKey})", cancellationToken);
        if (!await db.Accounts.AnyAsync(a => a.Id == accountId, cancellationToken))
        {
            return RoleChangeOutcome.AccountNotFound;
        }

        var existing = await db.AccountRoles
            .SingleOrDefaultAsync(r => r.AccountId == accountId && r.Role == role, cancellationToken);
        var now = time.GetUtcNow();
        if (action == RoleAuditAction.Granted)
        {
            if (existing is not null)
            {
                return RoleChangeOutcome.Unchanged;
            }

            db.AccountRoles.Add(AccountRole.Of(accountId, role, now));
        }
        else
        {
            if (existing is null)
            {
                return RoleChangeOutcome.Unchanged;
            }

            if (role == Roles.Admin
                && await db.AccountRoles.CountAsync(r => r.Role == Roles.Admin, cancellationToken) == 1)
            {
                return RoleChangeOutcome.LastAdmin;
            }

            db.AccountRoles.Remove(existing);
        }

        db.RoleAudit.Add(RoleAuditEntry.Of(accountId, role, action, change, now));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RoleChangeOutcome.Changed;
    }
}
