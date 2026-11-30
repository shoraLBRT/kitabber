namespace Platform.Modules.Identity.Access;

/// <summary>
/// A platform role granted to an account (ADR-0168): moderator, editor or admin, one row each. The row goes with the
/// account when it is deleted.
/// </summary>
public sealed class AccountRole
{
    private AccountRole()
    {
    }

    public Guid AccountId { get; private set; }

    public string Role { get; private set; } = string.Empty;

    public DateTimeOffset GrantedAt { get; private set; }

    internal static AccountRole Of(Guid accountId, string role, DateTimeOffset at) =>
        new() { AccountId = accountId, Role = role, GrantedAt = at };
}

/// <summary>What happened to a role in the journal.</summary>
public enum RoleAuditAction
{
    Granted = 1,
    Revoked = 2,
}

/// <summary>How the role was changed: by the migrator's command on the stand or through the admin API.</summary>
public enum RoleAuditSource
{
    Command = 1,
    Api = 2,
}

/// <summary>
/// One line of the role journal (ADR-0168): who granted or revoked which role of which account, when and how. Rows are
/// only added: no code path changes or removes one, the database refuses an update, and they outlive the account, keeping only identifiers.
/// </summary>
public sealed class RoleAuditEntry
{
    private RoleAuditEntry()
    {
    }

    /// <summary>The line's number: lines are numbered in the order they were written.</summary>
    public long Id { get; private set; }

    public DateTimeOffset At { get; private set; }

    /// <summary>The admin who made the change; <c>null</c> for the migrator's command (the stand's operator).</summary>
    public Guid? ActorAccountId { get; private set; }

    public Guid AccountId { get; private set; }

    public string Role { get; private set; } = string.Empty;

    public RoleAuditAction Action { get; private set; }

    public RoleAuditSource Source { get; private set; }

    internal static RoleAuditEntry Of(
        Guid accountId, string role, RoleAuditAction action, RoleChange change, DateTimeOffset at) =>
        new()
        {
            At = at,
            ActorAccountId = change.Actor,
            AccountId = accountId,
            Role = role,
            Action = action,
            Source = change.Source,
        };
}

/// <summary>Who changes a role and how: the admin's account through the API, or nobody's through the command.</summary>
public sealed record RoleChange(Guid? Actor, RoleAuditSource Source)
{
    public static RoleChange ByCommand { get; } = new(null, RoleAuditSource.Command);

    public static RoleChange ByAdmin(Guid admin) => new(admin, RoleAuditSource.Api);
}
