using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.Email;

namespace Platform.Modules.Identity.Access;

/// <summary>The roles and the rights of the signed-in account, for a client to show what it may do.</summary>
/// <param name="Roles">The platform roles granted to the account (moderator, editor, admin); empty for a user.</param>
/// <param name="Permissions">The rights the account has everywhere, in the order of the matrix.</param>
public sealed record AccountAccessView(IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions);

/// <summary>
/// The roles API (ADR-0168): <c>GET /api/v1/account/roles</c> answers the signed-in account's roles and rights; the
/// admin's <c>/api/v1/admin/roles</c> lists the holders, grants and revokes a role (<c>PUT</c>/<c>DELETE
/// …/{role}/accounts/{accountId}</c>) and reads the journal (<c>GET …/audit</c>). The journal has no endpoint that
/// changes it: its lines are written only by the grants and revokes themselves.
/// </summary>
public sealed class RoleEndpoints : IApiEndpoints
{
    public const string UnknownRoleCode = "unknown_role";
    public const string AccountNotFoundCode = "account_not_found";
    public const string LastAdminCode = "last_admin";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet("/account/roles", AccessAsync)
            .RequireAuthorization()
            .WithTags("Account")
            .Produces<AccountAccessView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetAccountAccess")
            .WithSummary("Answers the platform roles of the signed-in account and the rights they give");

        var admin = v1.MapGroup("/admin/roles").WithTags("Admin")
            .AllowedWhileRestricted("Managing roles is an admin's act, not the account's own content.");
        admin.MapGet(string.Empty, HoldersAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.RolesManage))
            .Produces<RoleHolderView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListRoleHolders")
            .WithSummary("Lists every account with a platform role, from the highest role");
        admin.MapPut("/{role}/accounts/{accountId:guid}", GrantAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.RolesManage))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GrantRole")
            .WithSummary("Grants a platform role to an account and writes it to the role journal");
        admin.MapDelete("/{role}/accounts/{accountId:guid}", RevokeAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.RolesManage))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RevokeRole")
            .WithSummary("Revokes a platform role of an account, unless it is the last admin, and writes it to the journal");
        admin.MapGet("/audit", AuditAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AuditRead))
            .Produces<RoleAuditView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListRoleAudit")
            .WithSummary("Lists the newest lines of the role journal, of one account or of all");
    }

    private static async Task<IResult> AccessAsync(ClaimsPrincipal user, AccountRoles roles, CancellationToken ct)
    {
        if (AccountClaims.IdOf(user) is not { } id)
        {
            return TypedResults.Unauthorized();
        }

        var granted = await roles.OfAsync(id, ct);
        var rank = granted.Count == 0 ? Roles.RankOf(Roles.User) : Roles.RankOf(granted[^1]);
        return TypedResults.Ok(new AccountAccessView(
            granted,
            [.. Permissions.All.Where(p => Permissions.AllowsEverywhere(rank, p)).Select(p => p.Name)]));
    }

    private static async Task<IResult> HoldersAsync(AccountRoles roles, CancellationToken ct) =>
        TypedResults.Ok(await roles.HoldersAsync(ct));

    private static async Task<IResult> AuditAsync(Guid? accountId, int? limit, AccountRoles roles, CancellationToken ct) =>
        TypedResults.Ok(await roles.AuditAsync(accountId, limit ?? 50, ct));

    private static async Task<IResult> GrantAsync(
        string role, Guid accountId, ClaimsPrincipal user, AccountRoles roles, CancellationToken ct) =>
        Answer(await roles.GrantAsync(accountId, role, RoleChange.ByAdmin(AccountClaims.IdOf(user)!.Value), ct));

    private static async Task<IResult> RevokeAsync(
        string role, Guid accountId, ClaimsPrincipal user, AccountRoles roles, CancellationToken ct) =>
        Answer(await roles.RevokeAsync(accountId, role, RoleChange.ByAdmin(AccountClaims.IdOf(user)!.Value), ct));

    private static IResult Answer(RoleChangeOutcome outcome) => outcome switch
    {
        RoleChangeOutcome.Changed or RoleChangeOutcome.Unchanged => TypedResults.NoContent(),
        RoleChangeOutcome.UnknownRole => ApiProblems.Problem(StatusCodes.Status400BadRequest, UnknownRoleCode,
            "No such role", $"A platform role is one of: {string.Join(", ", Roles.Assignable)}."),
        RoleChangeOutcome.AccountNotFound => ApiProblems.Problem(StatusCodes.Status404NotFound, AccountNotFoundCode,
            "No such account", "There is no account with this id."),
        _ => ApiProblems.Problem(StatusCodes.Status409Conflict, LastAdminCode, "The last admin",
            "Grant the admin role to another account before revoking this one."),
    };
}
