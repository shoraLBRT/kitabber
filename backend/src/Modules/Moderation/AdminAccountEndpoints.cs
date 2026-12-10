using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Media.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>The public profile of an account: its personal blog's name, nickname and avatar.</summary>
/// <param name="BlogId">The personal blog.</param>
/// <param name="Name">The name; <c>null</c> until the owner sets it.</param>
/// <param name="Nickname">The short address without <c>@</c>; <c>null</c> until the owner sets it.</param>
/// <param name="AvatarSources">The avatar for every screen density, narrowest first; empty without an avatar.</param>
/// <param name="Verified">
/// The administration marked the blog as authentic (E16-09, ADR-0259); an administrator puts and takes the mark on the card
/// through <c>PUT /api/v1/admin/blogs/{blogId}/verification</c>.
/// </param>
public sealed record AccountProfileView(
    Guid BlogId, string? Name, string? Nickname, IReadOnlyList<ImageSource> AvatarSources, bool Verified = false);

/// <summary>An account in the panel's list of users: no personal data.</summary>
/// <param name="Id">The account.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="Status"><c>active</c> or <c>pending</c> (a registration waiting for its email to be confirmed).</param>
/// <param name="Roles">Its platform roles, lowest first.</param>
/// <param name="Profile">Its public profile; <c>null</c> while it has no personal blog.</param>
/// <param name="Bans">The kinds of the bans that hold on it now.</param>
public sealed record AdminAccountView(
    Guid Id,
    DateTimeOffset CreatedAt,
    string Status,
    IReadOnlyList<string> Roles,
    AccountProfileView? Profile,
    IReadOnlyList<string> Bans);

/// <summary>The user card of the panel (E15-11, ADR-0174): everything the staff need, but the personal data.</summary>
/// <param name="Id">The account.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="Status"><c>active</c> or <c>pending</c>.</param>
/// <param name="Roles">Its platform roles, lowest first.</param>
/// <param name="Profile">Its public profile; <c>null</c> while it has no personal blog.</param>
/// <param name="Bans">The bans that hold on it now.</param>
/// <param name="Sanctions">
/// Its history in the moderators' journal, newest first: the sanctions of its posts and its bans, put and lifted.
/// </param>
/// <param name="RoleHistory">The role journal of the account, newest first.</param>
public sealed record AdminAccountCardView(
    Guid Id,
    DateTimeOffset CreatedAt,
    string Status,
    IReadOnlyList<string> Roles,
    AccountProfileView? Profile,
    IReadOnlyList<BanView> Bans,
    IReadOnlyList<JournalEntryView> Sanctions,
    IReadOnlyList<AccountRoleChange> RoleHistory);

/// <summary>
/// The users of the admin panel (E15-11, ADR-0174): <c>GET /api/v1/admin/accounts?q=</c> finds accounts by nickname,
/// name or id — and by email for those who may see personal data — newest first, by pages; <c>GET …/{accountId}</c>
/// is the user card. Both are composed from the contracts of Identity (the account and its roles), Blogs (the profile)
/// and this module's bans and journal; neither carries personal data, which Identity answers apart and by need.
/// </summary>
public sealed class AdminAccountEndpoints : IApiEndpoints
{
    public const string AccountNotFoundCode = "admin.account_not_found";
    public const string EmailSearchForbiddenCode = "admin.email_search_forbidden";

    /// <summary>The most lines of each history the card carries.</summary>
    public const int HistoryLines = 100;

    private const string _listMode = "list";
    private const string _searchMode = "search";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var accounts = v1.MapGroup("/admin/accounts").WithTags("Admin");
        accounts.MapGet(string.Empty, ListAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AccountsView))
            .Produces<CursorPage<AdminAccountView>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListAdminAccounts")
            .WithSummary("Finds accounts by nickname, name, id or (with the right to personal data) email, newest first");
        accounts.MapGet("/{accountId:guid}", CardAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.AccountsView))
            .Produces<AdminAccountCardView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetAdminAccount")
            .WithSummary("Answers the user card: profile, roles, bans, the history of sanctions and of roles");
    }

    /// <summary>Whether the query looks like an email: something before an <c>@</c> (a nickname may start with one).</summary>
    public static bool IsEmail(string query) => query.IndexOf('@', StringComparison.Ordinal) > 0;

    private static async Task<IResult> ListAsync(
        string? q,
        [AsParameters] PageQuery page,
        ClaimsPrincipal user,
        IAuthorizationService authorization,
        IAccountDirectory directory,
        IBlogDirectory blogs,
        AccountBans bans,
        CancellationToken ct)
    {
        var request = page.ToRequest<AdminAccountCursor>();
        var query = q?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            var before = BeforeOf(request, _listMode);
            var records = await directory.PageAsync(before, request.FetchCount, ct);
            var listed = request.ToPage(records, r => new AdminAccountCursor(_listMode, r.Id));
            var cards = await blogs.CardsAsync([], [.. listed.Items.Select(r => r.Id)], ct);
            return TypedResults.Ok(new CursorPage<AdminAccountView>(
                await ViewsAsync(listed.Items, cards, bans, ct), listed.NextCursor));
        }

        if (Guid.TryParse(query, out var id) || IsEmail(query))
        {
            if (!Guid.TryParse(query, out id))
            {
                var allowed = await authorization.AuthorizeAsync(
                    user, Permissions.Policy(Permissions.AccountsPrivateView));
                if (!allowed.Succeeded)
                {
                    return ApiProblems.Problem(StatusCodes.Status403Forbidden, EmailSearchForbiddenCode,
                        "Email search is not allowed", "Only those who may see personal data search by email.");
                }

                id = await directory.FindByEmailAsync(query, ct) ?? Guid.Empty;
            }

            var found = await directory.FindAsync([id], ct);
            var cards = await blogs.CardsAsync([], [.. found.Select(r => r.Id)], ct);
            return TypedResults.Ok(new CursorPage<AdminAccountView>(await ViewsAsync(found, cards, bans, ct), null));
        }

        var matched = await blogs.SearchPersonalAsync(query, BeforeOf(request, _searchMode), request.FetchCount, ct);
        var blogPage = request.ToPage(matched, c => new AdminAccountCursor(_searchMode, c.Id));
        var owners = await directory.FindAsync([.. blogPage.Items.Select(c => c.OwnerAccountId!.Value)], ct);
        var byOwner = owners.ToDictionary(r => r.Id);
        var ordered = blogPage.Items.Where(c => byOwner.ContainsKey(c.OwnerAccountId!.Value))
            .Select(c => byOwner[c.OwnerAccountId!.Value])
            .ToList();
        return TypedResults.Ok(new CursorPage<AdminAccountView>(
            await ViewsAsync(ordered, blogPage.Items, bans, ct), blogPage.NextCursor));
    }

    private static async Task<IResult> CardAsync(
        Guid accountId,
        IAccountDirectory directory,
        IBlogDirectory blogs,
        AccountBans bans,
        PostSanctions sanctions,
        CancellationToken ct)
    {
        if ((await directory.FindAsync([accountId], ct)).SingleOrDefault() is not { } account)
        {
            return ApiProblems.NotFound(AccountNotFoundCode, "There is no account with this id.");
        }

        var cards = await blogs.CardsAsync([], [accountId], ct);
        var holding = await bans.HoldingAsync(accountId, ct);
        var journal = await sanctions.JournalAsync(null, accountId, HistoryLines, ct);
        var roles = await directory.RoleHistoryAsync(accountId, HistoryLines, ct);
        return TypedResults.Ok(new AdminAccountCardView(
            account.Id,
            account.CreatedAt,
            account.Status,
            account.Roles,
            ProfileOf(cards.FirstOrDefault(c => c.Kind == BlogKind.Personal && c.OwnerAccountId == accountId)),
            [.. holding.Select(ModerationEndpoints.View)],
            [.. journal.Select(ModerationEndpoints.View)],
            roles));
    }

    private static Guid? BeforeOf(PageRequest<AdminAccountCursor> request, string mode) => request.After switch
    {
        null => null,
        { Mode: var m } cursor when m == mode => cursor.Before,
        _ => throw new ApiProblemException(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidCursor,
            "Invalid cursor", "The cursor belongs to another list. Start again without a cursor."),
    };

    private static async Task<IReadOnlyList<AdminAccountView>> ViewsAsync(
        IReadOnlyList<AccountRecord> records, IReadOnlyList<BlogCard> cards, AccountBans bans, CancellationToken ct)
    {
        var kinds = await bans.HoldingKindsAsync([.. records.Select(r => r.Id)], ct);
        return
        [
            .. records.Select(r => new AdminAccountView(
                r.Id,
                r.CreatedAt,
                r.Status,
                r.Roles,
                ProfileOf(cards.FirstOrDefault(c => c.Kind == BlogKind.Personal && c.OwnerAccountId == r.Id)),
                [.. kinds[r.Id].Order(StringComparer.Ordinal)])),
        ];
    }

    private static AccountProfileView? ProfileOf(BlogCard? card) =>
        card is null
            ? null
            : new AccountProfileView(card.Id, card.Name, card.Nickname, card.AvatarSources, card.Verified);
}

/// <summary>Where a page of the users ends: the list of all accounts and a search page by different keys.</summary>
/// <param name="Mode"><c>list</c> (by account) or <c>search</c> (by personal blog).</param>
/// <param name="Before">The last account or blog of the page.</param>
internal sealed record AdminAccountCursor(string Mode, Guid Before);
