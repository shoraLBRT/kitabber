using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Pages;

/// <summary>A static page as the site shows it (ADR-0178).</summary>
/// <param name="Slug">The address: <c>about</c>, <c>rules</c>, <c>privacy</c> or <c>recommendations</c>.</param>
/// <param name="Title">The title.</param>
/// <param name="Body">The text: paragraphs split by an empty line, <c>## </c> starts a heading, <c>- </c> an item of a list.</param>
/// <param name="Revision">The number of the shown revision; 0 while no text has been saved.</param>
/// <param name="UpdatedAt">When the shown revision was saved; <c>null</c> for the placeholder.</param>
/// <param name="Placeholder">No text has been saved yet: the page shows the placeholder of the catalog.</param>
public sealed record StaticPageView(
    string Slug, string Title, string Body, int Revision, DateTimeOffset? UpdatedAt, bool Placeholder);

/// <summary>A static page in the admin panel's list (ADR-0178).</summary>
/// <param name="Slug">The address.</param>
/// <param name="Title">The current title.</param>
/// <param name="Revision">The number of the current revision; 0 while no text has been saved.</param>
/// <param name="UpdatedAt">When the current revision was saved.</param>
/// <param name="UpdatedBy">Who saved it.</param>
public sealed record AdminStaticPageSummary(
    string Slug, string Title, int Revision, DateTimeOffset? UpdatedAt, Guid? UpdatedBy);

/// <summary>A revision of a static page in its history (ADR-0178).</summary>
/// <param name="Number">From 1; the highest is the current text.</param>
/// <param name="Title">The title of that revision.</param>
/// <param name="Body">The text of that revision.</param>
/// <param name="EditedAt">When it was saved.</param>
/// <param name="EditedBy">The administrator who saved it.</param>
public sealed record StaticPageRevisionView(int Number, string Title, string Body, DateTimeOffset EditedAt, Guid EditedBy);

/// <summary>A new text of a static page (ADR-0178).</summary>
/// <param name="Title">From 1 to <see cref="StaticPageRevision.TitleMaxLength"/> characters.</param>
/// <param name="Body">From 1 to <see cref="StaticPageRevision.BodyMaxLength"/> characters.</param>
/// <param name="Revision">The revision the edit was made from; another one saved since is a conflict, not an overwrite.</param>
public sealed record StaticPageInput(string? Title, string? Body, int Revision);

/// <summary>
/// The static pages (E15-15, FR-MOD, ADR-0178). <c>GET /api/v1/pages/{slug}</c> is open to anyone: the site's server
/// reads it to render the page. <c>/api/v1/admin/pages</c>, under <c>settings.manage</c>, lists the pages, saves a new
/// text as a new revision and gives the history of revisions.
/// </summary>
public sealed class StaticPageEndpoints : IApiEndpoints
{
    /// <summary>The problem code of an address the site has no page at.</summary>
    public const string NotFoundCode = "pages.not_found";

    /// <summary>The problem code of an edit made from a revision that is no longer the current one.</summary>
    public const string RevisionConflictCode = "pages.revision_conflict";

    /// <summary>How many revisions the history gives, newest first.</summary>
    public const int HistoryLimit = 50;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet("/pages/{slug}", GetAsync)
            .WithTags("Pages")
            .Produces<StaticPageView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetStaticPage")
            .WithSummary("A static page of the site: its current text, or the placeholder while none is saved");

        var admin = v1.MapGroup("/admin/pages").WithTags("Admin")
            .RequireAuthorization(Permissions.Policy(Permissions.SettingsManage));
        admin.MapGet(string.Empty, ListAsync)
            .Produces<AdminStaticPageSummary[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListAdminStaticPages")
            .WithSummary("Lists every static page with its current revision");
        admin.MapPut("/{slug}", SaveAsync)
            .AllowedWhileRestricted("Editing a static page is an admin's act, not the account's own content.")
            .Produces<StaticPageView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SaveAdminStaticPage")
            .WithSummary("Saves a new text of a static page as its next revision");
        admin.MapGet("/{slug}/revisions", HistoryAsync)
            .Produces<StaticPageRevisionView[]>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListAdminStaticPageRevisions")
            .WithSummary("The history of a static page: its latest revisions, newest first");
    }

    /// <summary>The problems of <paramref name="input"/> by field; empty when it is valid.</summary>
    public static Dictionary<string, string[]> Problems(StaticPageInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new Dictionary<string, string[]>();
        var title = input.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > StaticPageRevision.TitleMaxLength)
        {
            errors["title"] = [$"Заголовок — от 1 до {StaticPageRevision.TitleMaxLength} символов."];
        }

        var body = Normalize(input.Body);
        if (body.Length == 0 || body.Length > StaticPageRevision.BodyMaxLength)
        {
            errors["body"] = [$"Текст — от 1 до {StaticPageRevision.BodyMaxLength} символов."];
        }

        if (input.Revision < 0)
        {
            errors["revision"] = ["Номер правки не может быть отрицательным."];
        }

        return errors;
    }

    /// <summary>The text as it is kept: line ends as <c>\n</c>, no blank lines or spaces around it.</summary>
    public static string Normalize(string? body) =>
        (body ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();

    private static async Task<IResult> GetAsync(string slug, PagesDbContext db, CancellationToken ct)
    {
        if (StaticPageCatalog.Find(slug) is not { } page)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var current = await CurrentAsync(db, page.Slug, ct);
        return TypedResults.Ok(View(page, current));
    }

    private static async Task<IResult> ListAsync(PagesDbContext db, CancellationToken ct)
    {
        var latest = await db.Revisions.AsNoTracking()
            .GroupBy(r => r.Slug)
            .Select(g => g.OrderByDescending(r => r.Number).First())
            .ToListAsync(ct);
        var bySlug = latest.ToDictionary(r => r.Slug, StringComparer.Ordinal);
        return TypedResults.Ok(StaticPageCatalog.All.Select(page => bySlug.TryGetValue(page.Slug, out var r)
                ? new AdminStaticPageSummary(page.Slug, r.Title, r.Number, r.EditedAt, r.EditedBy)
                : new AdminStaticPageSummary(page.Slug, page.Title, 0, null, null))
            .ToArray());
    }

    private static async Task<IResult> SaveAsync(
        string slug, StaticPageInput input, ClaimsPrincipal user, PagesDbContext db, TimeProvider time,
        CancellationToken ct)
    {
        if (StaticPageCatalog.Find(slug) is not { } page)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (Problems(input) is { Count: > 0 } errors)
        {
            return ApiProblems.Validation(errors);
        }

        var current = await CurrentAsync(db, page.Slug, ct);
        if ((current?.Number ?? 0) != input.Revision)
        {
            return Conflict();
        }

        var revision = new StaticPageRevision
        {
            Slug = page.Slug,
            Number = input.Revision + 1,
            Title = input.Title!.Trim(),
            Body = Normalize(input.Body),
            EditedAt = time.GetUtcNow(),
            EditedBy = AccountOf(user) ?? Guid.Empty,
        };
        db.Revisions.Add(revision);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another administrator saved the same next number first: the key (slug, number) refused this one.
            return Conflict();
        }

        return TypedResults.Ok(View(page, revision));
    }

    private static async Task<IResult> HistoryAsync(string slug, PagesDbContext db, CancellationToken ct)
    {
        if (StaticPageCatalog.Find(slug) is not { } page)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var revisions = await db.Revisions.AsNoTracking()
            .Where(r => r.Slug == page.Slug)
            .OrderByDescending(r => r.Number)
            .Take(HistoryLimit)
            .Select(r => new StaticPageRevisionView(r.Number, r.Title, r.Body, r.EditedAt, r.EditedBy))
            .ToArrayAsync(ct);
        return TypedResults.Ok(revisions);
    }

    private static Task<StaticPageRevision?> CurrentAsync(PagesDbContext db, string slug, CancellationToken ct) =>
        db.Revisions.AsNoTracking()
            .Where(r => r.Slug == slug)
            .OrderByDescending(r => r.Number)
            .FirstOrDefaultAsync(ct);

    private static StaticPageView View(StaticPageDefinition page, StaticPageRevision? current) =>
        current is null
            ? new StaticPageView(page.Slug, page.Title, page.Placeholder, 0, null, Placeholder: true)
            : new StaticPageView(page.Slug, current.Title, current.Body, current.Number, current.EditedAt, Placeholder: false);

    private static IResult Conflict() =>
        ApiProblems.Conflict(RevisionConflictCode, "Страницу уже изменили. Откройте её заново и повторите правку.");

    private static Guid? AccountOf(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && Guid.TryParse((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value, out var id)
            ? id
            : null;
}
