using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// The position in «Просмотренные» (ADR-0195): when the last post of a page was opened and its id, which breaks ties.
/// </summary>
/// <param name="ViewedAt">When the person last opened the last post of the page.</param>
/// <param name="PostId">Its id.</param>
public sealed record ViewedFeedCursor(DateTimeOffset ViewedAt, Guid PostId);

/// <summary>
/// <c>/api/v1/feeds/viewed</c> (E08-10, FR-FEED, ADR-0195): the feed «Просмотренные» — the published posts the
/// signed-in person opened, the latest opening first, page by page with a cursor (ADR-0006), and the clearing of that
/// history. Only the person's own history: the route takes no one else's account. A post no longer published is left
/// out, and so is what the reader keeps out of the feeds (ADR-0091). The answer is one person's, so it is never cached.
/// </summary>
public sealed class ViewedFeedEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        var feeds = v1.MapGroup("/feeds").WithTags("Feeds");
        feeds.MapGet("/viewed", GetAsync)
            .RequireAuthorization()
            .Produces<CursorPage<FeedPostView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetViewedFeed")
            .WithSummary("The published posts the signed-in person opened, the latest opening first, page by page");
        feeds.MapDelete("/viewed", ClearAsync)
            .AllowedWhileRestricted("Clearing one's own history of opened posts shows nothing new.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("ClearViewedFeed")
            .WithSummary("Clears the signed-in person's history of opened posts");
    }

    private static async Task<IResult> GetAsync(
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        HttpContext http,
        PostsDbContext db,
        IEnumerable<IFeedExclusionSource> exclusionSources,
        IMediaLibrary media,
        IBlogDirectory blogs,
        ICommentDirectory comments,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } reader)
        {
            return TypedResults.Unauthorized();
        }

        var page = query.ToRequest<ViewedFeedCursor>();
        http.Response.Headers.CacheControl = "private, no-store";

        var viewed = db.ViewedPosts.AsNoTracking().Where(v => v.AccountId == reader);
        if (page.After is { } after)
        {
            viewed = viewed.Where(v => EF.Functions.LessThan(
                ValueTuple.Create(v.ViewedAt, v.PostId), ValueTuple.Create(after.ViewedAt, after.PostId)));
        }

        var rows = await viewed
            .Join(
                db.Posts.AsNoTracking().Where(p => p.Status == PostStatus.Published && p.PublishedAt != null),
                v => v.PostId,
                p => p.Id,
                (v, p) => new { v.ViewedAt, Post = p })
            .OrderByDescending(r => r.ViewedAt).ThenByDescending(r => r.Post.Id)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var result = page.ToPage(rows, r => new ViewedFeedCursor(r.ViewedAt, r.Post.Id));
        var cards = await FeedPostViews.BuildAsync(
            [.. result.Items.Select(r => r.Post)], db, media, blogs, comments, ct);
        return TypedResults.Ok(await ReaderExclusions.ApplyAsync(
            new CursorPage<FeedPostView>(cards, result.NextCursor),
            await ReaderExclusions.ForAsync(reader, exclusionSources, ct), db, ct));
    }

    private static async Task<IResult> ClearAsync(ClaimsPrincipal user, ViewedHistory history, CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } reader)
        {
            return TypedResults.Unauthorized();
        }

        await history.ClearAsync(reader, ct);
        return TypedResults.NoContent();
    }
}
