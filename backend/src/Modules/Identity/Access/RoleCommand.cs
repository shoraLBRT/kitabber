using System.Globalization;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Identity.Access;

/// <summary>
/// The operator's command for the roles (ADR-0168), run by the migrator on a stand: <c>roles</c> lists the holders,
/// <c>roles grant|revoke &lt;email|account-id&gt; &lt;role&gt;</c> changes one, <c>roles audit</c> prints the newest
/// lines of the journal. It is how the first admin is made, before anyone can use the admin API; every change is
/// written to the journal with the source «command» and no actor.
/// </summary>
public static class RoleCommand
{
    public const string Usage = "usage: roles | roles grant|revoke <email|account-id> <role> | roles audit";

    /// <returns>The exit code: 0 done, 2 a wrong command, an unknown role or account, or the last admin.</returns>
    public static async Task<int> RunAsync(
        AccountRoles roles,
        IReadOnlyList<string> words,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        switch (words)
        {
            case []:
                foreach (var holder in await roles.HoldersAsync(cancellationToken))
                {
                    await output.WriteLineAsync($"{holder.AccountId:D} {holder.Role} {Time(holder.GrantedAt)}");
                }

                return 0;
            case ["audit"]:
                foreach (var line in await roles.AuditAsync(null, AccountRoles.MaxAuditLines, cancellationToken))
                {
                    await output.WriteLineAsync(
                        $"{Time(line.At)} {line.Action} {line.Role} {line.AccountId:D} by {line.ActorAccountId?.ToString("D") ?? "-"} via {line.Source}");
                }

                return 0;
            case ["grant" or "revoke", var who, var role]:
                if (!Roles.IsAssignable(role))
                {
                    await error.WriteLineAsync($"Unknown role '{role}'. Known: {string.Join(", ", Roles.Assignable)}");
                    return 2;
                }

                if (await roles.FindAccountAsync(who, cancellationToken) is not { } account)
                {
                    await error.WriteLineAsync($"No account '{who}'.");
                    return 2;
                }

                var grant = words[0] == "grant";
                var outcome = grant
                    ? await roles.GrantAsync(account, role, RoleChange.ByCommand, cancellationToken)
                    : await roles.RevokeAsync(account, role, RoleChange.ByCommand, cancellationToken);
                switch (outcome)
                {
                    case RoleChangeOutcome.Changed:
                        await output.WriteLineAsync($"{account:D} {(grant ? "granted" : "revoked")} {role}");
                        return 0;
                    case RoleChangeOutcome.Unchanged:
                        await output.WriteLineAsync($"{account:D} {(grant ? "already has" : "does not have")} {role}");
                        return 0;
                    case RoleChangeOutcome.LastAdmin:
                        await error.WriteLineAsync("The last admin: grant admin to another account first.");
                        return 2;
                    default:
                        await error.WriteLineAsync($"No account '{who}'.");
                        return 2;
                }

            default:
                await error.WriteLineAsync(Usage);
                return 2;
        }
    }

    private static string Time(DateTimeOffset at) => at.ToString("u", CultureInfo.InvariantCulture);
}
