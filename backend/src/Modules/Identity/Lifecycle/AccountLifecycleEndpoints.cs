using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.Email;

namespace Platform.Modules.Identity.Lifecycle;

/// <param name="Content">What happens to the posts and comments: <c>anonymize</c> or <c>delete</c>.</param>
public sealed record AccountDeletionRequest(string? Content);

/// <summary>
/// <c>/api/v1/account/lifecycle</c> (E03-11, FR-AUTH, ADR-0180): the signed-in account's state, freezing and
/// unfreezing it, asking to delete it and restoring it within the waiting period. A restricted account may do all of it:
/// these are the owner's own data, not content.
/// </summary>
public sealed class AccountLifecycleEndpoints : IApiEndpoints
{
    private const string _ownData = "Freezing and deleting the account are the owner's own data.";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var lifecycle = v1.MapGroup("/account/lifecycle").RequireAuthorization().WithTags("Account");
        lifecycle.MapGet(string.Empty, GetAsync)
            .Produces<AccountLifecycleState>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetAccountLifecycle")
            .WithSummary("Whether the signed-in account is frozen or waits for its erasure");
        lifecycle.MapPut("/freeze", (ClaimsPrincipal user, AccountLifecycle accounts, CancellationToken ct) =>
                AnswerAsync(user, id => accounts.FreezeAsync(id, ct)))
            .AllowedWhileRestricted(_ownData)
            .Produces<AccountLifecycleState>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("FreezeAccount")
            .WithSummary("Freezes the account: its profile is hidden from others");
        lifecycle.MapDelete("/freeze", (ClaimsPrincipal user, AccountLifecycle accounts, CancellationToken ct) =>
                AnswerAsync(user, id => accounts.UnfreezeAsync(id, ct)))
            .AllowedWhileRestricted(_ownData)
            .Produces<AccountLifecycleState>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("UnfreezeAccount")
            .WithSummary("Unfreezes the account");
        lifecycle.MapPut("/deletion", RequestDeletionAsync)
            .AllowedWhileRestricted(_ownData)
            .Produces<AccountLifecycleState>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("RequestAccountDeletion")
            .WithSummary("Deletes the account after the waiting period, with the fate of its posts and comments");
        lifecycle.MapDelete("/deletion", (ClaimsPrincipal user, AccountLifecycle accounts, CancellationToken ct) =>
                AnswerAsync(user, id => accounts.RestoreAsync(id, ct)))
            .AllowedWhileRestricted(_ownData)
            .Produces<AccountLifecycleState>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("RestoreAccount")
            .WithSummary("Takes the deletion back within the waiting period");
    }

    private static Task<IResult> GetAsync(ClaimsPrincipal user, AccountLifecycle accounts, CancellationToken ct) =>
        AnswerAsync(user, id => accounts.GetAsync(id, ct));

    private static async Task<IResult> RequestDeletionAsync(
        AccountDeletionRequest request, ClaimsPrincipal user, AccountLifecycle accounts, CancellationToken ct)
    {
        var content = request.Content?.Trim().ToLowerInvariant();
        if (!AccountContentFates.IsKnown(content))
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["content"] = ["Что сделать с постами и комментариями — anonymize или delete."],
            });
        }

        return await AnswerAsync(user, id => accounts.RequestDeletionAsync(id, content!, ct));
    }

    private static async Task<IResult> AnswerAsync(
        ClaimsPrincipal user, Func<Guid, Task<AccountLifecycleState?>> act) =>
        AccountClaims.IdOf(user) is { } id && await act(id) is { } state
            ? TypedResults.Ok(state)
            : TypedResults.Unauthorized();
}
