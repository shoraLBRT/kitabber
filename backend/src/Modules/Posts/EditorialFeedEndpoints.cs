using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>The materials of the platform the widget above the main feeds shows (E08-11, ADR-0196).</summary>
/// <param name="Posts">The published materials, the latest marked first; empty when there are none.</param>
public sealed record EditorialFeedView(IReadOnlyList<FeedPostView> Posts);

/// <summary>
/// <c>/api/v1/feeds/editorial</c> (FR-FEED, E08-11, ADR-0196): the posts the editorial staff marked materials of the
/// platform (ADR-0194) that are published now, the latest marked first, for the widget above «Популярное» and «Свежее».
/// Public: a guest reads it too. The materials are read once for everyone into the feed cache (ADR-0080), which a mark
/// or its removal drops; the reader's exclusions (hidden posts and blogs, blocked authors, ADR-0091) are applied after
/// it. The reader's «скрывать просмотренные» (ADR-0195) is not: the widget is the platform's own short list, not a feed.
/// </summary>
public sealed class EditorialFeedEndpoints : IApiEndpoints
{
    /// <summary>How many materials the widget shows when not told otherwise.</summary>
    public const int DefaultLimit = 5;

    /// <summary>The most materials one read gives; also how many are read into the cache.</summary>
    public const int MaxLimit = 10;

    /// <summary>The name of the widget's list in the feed cache.</summary>
    public const string CacheName = "editorial";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/feeds").WithTags("Feeds")
            .MapGet("/editorial", GetAsync)
            .Produces<EditorialFeedView>()
            .ProducesValidationProblem()
            .WithName("GetEditorialFeed")
            .WithSummary("The published materials of the platform, the latest marked first, for the widget above the feeds")
            .WithDescription($"`limit` is from 1 to {MaxLimit}, {DefaultLimit} by default.");
    }

    private static async Task<IResult> GetAsync(
        [FromQuery] int? limit,
        PostsDbContext db,
        IMediaLibrary media,
        IBlogDirectory blogs,
        ICommentDirectory comments,
        FeedPageCache cache,
        ClaimsPrincipal user,
        IEnumerable<IFeedExclusionSource> exclusionSources,
        CancellationToken ct)
    {
        if (limit is < 1 or > MaxLimit)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["limit"] = [$"Число материалов — от 1 до {MaxLimit}."],
            });
        }

        // The whole stock is cached once, so a reader whose exclusions take some out still gets up to the limit.
        var stock = await cache.GetOrReadAsync(
            CacheName, MaxLimit, null, async token => await ReadAsync(db, media, blogs, comments, token), ct);
        var shown = await ReaderExclusions.ApplyAsync(stock!, await ReaderExclusions.ForAsync(user, exclusionSources, ct), db, ct);
        return TypedResults.Ok(new EditorialFeedView([.. shown.Items.Take(limit ?? DefaultLimit)]));
    }

    private static async Task<CursorPage<FeedPostView>> ReadAsync(
        PostsDbContext db,
        IMediaLibrary media,
        IBlogDirectory blogs,
        ICommentDirectory comments,
        CancellationToken ct)
    {
        // A repost is never marked (ADR-0194); a draft or a post taken off keeps its mark but is not shown.
        var rows = await db.Posts.AsNoTracking()
            .Where(p => p.EditorialAt != null
                && p.Status == PostStatus.Published
                && p.PublishedAt != null
                && p.RepostOfPostId == null)
            .OrderByDescending(p => p.EditorialAt).ThenByDescending(p => p.Id)
            .Take(MaxLimit)
            .ToListAsync(ct);
        var views = await PostEndpoints.ViewsAsync(rows, db, media, blogs, ct);
        return new CursorPage<FeedPostView>(await FeedPostViews.BuildAsync(views, blogs, comments, ct), null);
    }
}
