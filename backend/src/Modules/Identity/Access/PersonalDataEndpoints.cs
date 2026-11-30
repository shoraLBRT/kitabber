using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Identity.Email;

namespace Platform.Modules.Identity.Access;

/// <summary>
/// The personal data of an account by need (E15-11, ADR-0174): <c>POST /api/v1/admin/accounts/{accountId}/private</c>
/// answers the email, the ways to sign in and the devices to an admin who says why, and writes the view to its journal
/// in the same save; <c>GET /api/v1/admin/accounts/private-views</c> reads that journal. It is a <c>POST</c> because
/// every view writes a line. The user card of the panel (the Moderation module) never carries this data.
/// </summary>
public sealed class PersonalDataEndpoints : IApiEndpoints
{
    public const string AccountNotFoundCode = "account_not_found";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var admin = v1.MapGroup("/admin/accounts").WithTags("Admin")
            .AllowedWhileRestricted("Viewing personal data is an admin's act, not the account's own content.");
        admin.MapPost("/{accountId:guid}/private", ViewAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AccountsPrivateView))
            .Produces<PersonalDataResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ViewPersonalData")
            .WithSummary("Answers the personal data of an account to an admin who gives a reason, and journals the view");
        admin.MapGet("/private-views", ViewsAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AuditRead))
            .Produces<PersonalDataViewLine[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListPersonalDataViews")
            .WithSummary("Lists the newest views of personal data: who looked at whose, when and why");
    }

    private static async Task<IResult> ViewAsync(
        Guid accountId, PersonalDataRequest? request, ClaimsPrincipal user, PersonalData data, CancellationToken ct)
    {
        if (PersonalData.ValidReason(request?.Reason) is not { } reason)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reason"] =
                [
                    $"Укажите, зачем нужны персональные данные: от {PersonalDataView.ReasonMinLength} до "
                    + $"{PersonalDataView.ReasonMaxLength} символов.",
                ],
            });
        }

        return await data.ViewAsync(accountId, AccountClaims.IdOf(user)!.Value, reason, ct) is { } found
            ? TypedResults.Ok(found)
            : ApiProblems.Problem(StatusCodes.Status404NotFound, AccountNotFoundCode,
                "No such account", "There is no account with this id.");
    }

    private static async Task<IResult> ViewsAsync(Guid? accountId, int? limit, PersonalData data, CancellationToken ct) =>
        TypedResults.Ok(await data.ViewsAsync(accountId, limit ?? 50, ct));
}
