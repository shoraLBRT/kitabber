using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Pagination;

namespace Platform.Modules.Posts;

/// <summary>One draft of the section «Черновики» (E04-11, FR-PROFILE, ADR-0132).</summary>
/// <param name="Id">The draft: the editor opens it at <c>/write?draft=&lt;id&gt;</c>.</param>
/// <param name="BlogId">The blog it is in: the personal blog or a topic.</param>
/// <param name="Title"><c>null</c> for a draft without a title.</param>
/// <param name="Excerpt">
/// The start of its text without markup (at most <see cref="DraftListEndpoints.ExcerptLength"/> characters);
/// empty when the blocks have no text yet.
/// </param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it was last edited: the section is in this order, newest first.</param>
/// <param name="Revision">The version of the text (ADR-0131).</param>
/// <param name="PublishedAt">
/// When it was first published: a post its author took off (E07-08, ADR-0155), marked «снят с публикации»; <c>null</c>
/// for a draft never published.
/// </param>
public sealed record DraftView(
    Guid Id,
    Guid BlogId,
    string? Title,
    string Excerpt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Revision,
    DateTimeOffset? PublishedAt);

/// <summary>The position in the section «Черновики»: the last edit time, then the id (ADR-0006, ADR-0132).</summary>
public sealed record DraftListCursor(DateTimeOffset UpdatedAt, Guid Id);

/// <summary>
/// <c>/api/v1/posts/drafts</c> (E04-11, FR-PROFILE, ADR-0132): the signed-in author's own drafts, last edited first,
/// page by page with a cursor. The route takes no one else's account, so nobody sees another person's drafts;
/// deleted posts, published posts and reposts are not drafts. The answer is one person's, so it is never cached.
/// </summary>
public sealed class DraftListEndpoints : IApiEndpoints
{
    /// <summary>How long an excerpt of a draft's text is.</summary>
    public const int ExcerptLength = 200;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/posts").WithTags("Posts")
            .MapGet("/drafts", GetAsync)
            .RequireAuthorization()
            .Produces<CursorPage<DraftView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetOwnDrafts")
            .WithSummary("The signed-in author's own drafts, last edited first, page by page");
    }

    private static async Task<IResult> GetAsync(
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        HttpContext http,
        PostsDbContext db,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var page = query.ToRequest<DraftListCursor>();
        http.Response.Headers.CacheControl = "private, no-store";

        var drafts = db.Posts.AsNoTracking()
            .Where(p => p.AuthorAccountId == account && p.Status == PostStatus.Draft && p.RepostOfPostId == null);
        if (page.After is { } after)
        {
            drafts = drafts.Where(p => EF.Functions.LessThan(
                ValueTuple.Create(p.UpdatedAt, p.Id), ValueTuple.Create(after.UpdatedAt, after.Id)));
        }

        var rows = await drafts
            .OrderByDescending(p => p.UpdatedAt).ThenByDescending(p => p.Id)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var result = page.ToPage(rows, p => new DraftListCursor(p.UpdatedAt, p.Id));
        return TypedResults.Ok(new CursorPage<DraftView>(
            [.. result.Items.Select(p => new DraftView(
                p.Id, p.BlogId, p.Title, ExcerptOf(p.Body), p.CreatedAt, p.UpdatedAt, p.Revision, p.PublishedAt))],
            result.NextCursor));
    }

    /// <summary>The start of a draft's text on one line, cut at <see cref="ExcerptLength"/> characters.</summary>
    public static string ExcerptOf(string body)
    {
        var text = string.Join(' ', PostText.Of(body).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return text.Length <= ExcerptLength ? text : string.Concat(text.AsSpan(0, ExcerptLength - 1).TrimEnd(), "…");
    }
}
