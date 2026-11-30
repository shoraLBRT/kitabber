using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.Email;

namespace Platform.Modules.Identity.Access;

/// <summary>The requirement of a right's policy (<see cref="Permissions.Policy"/>).</summary>
public sealed class PermissionRequirement(PermissionDefinition permission) : IAuthorizationRequirement
{
    public PermissionDefinition Permission { get; } = permission;
}

/// <summary>
/// Checks a right of the matrix (ADR-0168). A guest's right needs nothing, a user's right needs a signed-in account, and
/// a higher one reads the account's roles from the database on every request: roles are not in the access token, so
/// a revoked role stops working on the next request instead of when the token expires. The query is one primary-key
/// lookup, made only by the endpoints that require a moderator's, an editor's or an admin's right.
/// </summary>
internal sealed class PermissionHandler(AccountRoles roles) : AuthorizationHandler<PermissionRequirement>
{
    private static readonly int _userRank = Roles.RankOf(Roles.User);

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var permission = requirement.Permission;
        if (Roles.RankOf(permission.MinimumRole) <= Roles.RankOf(Roles.Guest))
        {
            context.Succeed(requirement);
            return;
        }

        if (AccountClaims.IdOf(context.User) is not { } account)
        {
            return;
        }

        var rank = Roles.RankOf(permission.MinimumRole) <= _userRank && !permission.TopicScoped
            ? _userRank
            : await roles.RankAsync(account, (context.Resource as HttpContext)?.RequestAborted ?? CancellationToken.None);
        if (Permissions.AllowsEverywhere(rank, permission))
        {
            context.Succeed(requirement);
        }
    }
}

/// <summary>
/// The rank of an account for other modules (<see cref="IAccountRanks"/>, E15-05, ADR-0171): a missing account has
/// none, an account without a platform role is a user.
/// </summary>
internal sealed class AccountRanks(IdentityDbContext db, AccountRoles roles) : IAccountRanks
{
    public async Task<int?> RankAsync(Guid accountId, CancellationToken cancellationToken) =>
        await db.Accounts.AnyAsync(a => a.Id == accountId, cancellationToken)
            ? await roles.RankAsync(accountId, cancellationToken)
            : null;
}

internal static class PermissionPolicyRegistration
{
    /// <summary>A policy for every right of <see cref="Permissions.All"/>, its handler and the role service.</summary>
    public static IServiceCollection AddPermissionPolicies(this IServiceCollection services)
    {
        services.AddScoped<AccountRoles>();
        services.AddScoped<IAccountRanks, AccountRanks>();
        services.AddScoped<IAuthorizationHandler, PermissionHandler>();
        var builder = services.AddAuthorizationBuilder();
        foreach (var permission in Permissions.All)
        {
            builder.AddPolicy(Permissions.Policy(permission.Name), policy =>
            {
                if (permission.MinimumRole != Roles.Guest)
                {
                    policy.RequireAuthenticatedUser();
                }

                policy.AddRequirements(new PermissionRequirement(permission));
            });
        }

        return services;
    }
}
