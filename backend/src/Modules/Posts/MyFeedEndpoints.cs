using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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

/// <summary>
/// <c>/api/v1/feeds/my</c> (FR-FEED, E08-04, ADR-0089): «Моя лента» of the signed-in reader — the published posts of
/// the blogs and topics they are subscribed to (asked of <see cref="IBlogSubscriptions"/>, ADR-0085) and every post of
/// the people whose personal blogs they follow, wherever it is published; page by page, newest first with the
/// cursor of the fresh feed (ADR-0043) or, with <c>?sort=popular</c> (E08-04a), by hotness with the cursor of the popular
/// feed (ADR-0086). What any <see cref="IFeedExclusionSource"/> names for the reader is left out. The feed
/// is one reader's, so it is never put in the shared page cache (ADR-0080) and its answer is not to be cached.
/// </summary>
public sealed class MyFeedEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/feeds").WithTags("Feeds")
            .MapGet("/my", GetAsync)
            .RequireAuthorization()
            .Produces<CursorPage<FeedPostView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetMyFeed")
            .WithSummary("The published posts of the reader's subscriptions, newest first or by hotness, page by page with a cursor");
    }

    private static async Task<IResult> GetAsync(
        [AsParameters] PageQuery query,
        string? sort,
        ClaimsPrincipal user,
        HttpContext http,
        PostsDbContext db,
        IBlogSubscriptions subscriptions,
        IEnumerable<IFeedExclusionSource> exclusionSources,
        IMediaLibrary media,
        IBlogDirectory blogs,
        ICommentDirectory comments,
        ViewedHistory viewed,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } reader)
        {
            return TypedResults.Unauthorized();
        }

        if ((sort is null ? MyFeedSort.Date : MyFeedSorts.Parse(sort)) is not { } order)
        {
            var problem = new ApiProblemException(
                StatusCodes.Status400BadRequest, ApiErrorCodes.ValidationFailed, "Validation failed");
            problem.Extensions["errors"] = new Dictionary<string, string[]> { ["sort"] = [MyFeedSorts.Refusal] };
            throw problem;
        }

        // Each order has its own cursor; one of the other order is refused (invalid_cursor), as its values are missing.
        var byDate = order == MyFeedSort.Date ? query.ToRequest<FreshFeedCursor>() : null;
        var byHotness = order == MyFeedSort.Popular ? query.ToRequest<PopularFeedCursor>() : null;
        http.Response.Headers.CacheControl = "private, no-store";

        var subscribed = await subscriptions.SubscribedBlogsAsync(reader, ct);
        if (subscribed.Count == 0)
        {
            return TypedResults.Ok(new CursorPage<FeedPostView>([], null));
        }

        var blogIds = subscribed.Select(b => b.Id).ToList();
        var followed = subscribed
            .Where(b => b.Kind == BlogKind.Personal && b.OwnerAccountId is not null)
            .Select(b => b.OwnerAccountId!.Value)
            .ToList();
        var excluded = await ReaderExclusions.ForAsync(reader, exclusionSources, ct);

        var hiddenPosts = excluded.Posts.ToList();
        var hiddenBlogs = excluded.Blogs.ToList();
        var blocked = excluded.Authors.ToList();
        var blockedCoAuthors = excluded.CoAuthors.ToList();
        var posts = db.Posts.AsNoTracking()
            .Where(p => p.Status == PostStatus.Published && p.PublishedAt != null)
            .Where(p => blogIds.Contains(p.BlogId) || followed.Contains(p.AuthorAccountId)
                // A post is in the blog of its co-author too (E07-13, ADR-0232).
                || (p.CoAuthorAccountId != null && followed.Contains(p.CoAuthorAccountId.Value)))
            .Where(p => !hiddenPosts.Contains(p.Id)
                && !hiddenBlogs.Contains(p.BlogId)
                && !blocked.Contains(p.AuthorAccountId)
                && (p.CoAuthorAccountId == null || !blockedCoAuthors.Contains(p.CoAuthorAccountId.Value)))
            .WithShownOriginals(db);
        if (await viewed.HidesAsync(reader, ct))
        {
            // The posts the reader opened leave the query (E08-10, ADR-0195), so a page stays full; a repost goes with
            // its opened original.
            posts = posts.Where(p => !db.ViewedPosts.Any(v => v.AccountId == reader
                && (v.PostId == p.Id || v.PostId == p.RepostOfPostId)));
        }

        var result = byHotness is null
            ? await NewestAsync(posts, byDate!, ct)
            : await HottestAsync(posts, byHotness, db, ct);
        // The posts are already left out by the query; this drops a blocked author's best comment from a card.
        return TypedResults.Ok(await ReaderExclusions.ApplyAsync(
            new CursorPage<FeedPostView>(
                await FeedPostViews.BuildAsync(result.Items, db, media, blogs, comments, ct), result.NextCursor),
            excluded, db, ct));
    }

    private static async Task<CursorPage<Post>> NewestAsync(
        IQueryable<Post> posts, PageRequest<FreshFeedCursor> page, CancellationToken ct)
    {
        if (page.After is { } after)
        {
            posts = posts.Where(p => EF.Functions.LessThan(
                ValueTuple.Create(p.PublishedAt!.Value, p.Id), ValueTuple.Create(after.PublishedAt, after.Id)));
        }

        var rows = await posts
            .OrderByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        return page.ToPage(rows, p => new FreshFeedCursor(p.PublishedAt!.Value, p.Id));
    }

    // As in the popular feed, a post enters this order with the first hotness pass after its publication (ADR-0086).
    private static async Task<CursorPage<Post>> HottestAsync(
        IQueryable<Post> posts, PageRequest<PopularFeedCursor> page, PostsDbContext db, CancellationToken ct)
    {
        var ranked = db.Hotness.AsNoTracking().Join(posts, h => h.PostId, p => p.Id, (h, p) => new { h.Score, Post = p });
        if (page.After is { } after)
        {
            ranked = ranked.Where(r => EF.Functions.LessThan(
                ValueTuple.Create(r.Score, r.Post.Id), ValueTuple.Create(after.Score, after.Id)));
        }

        var rows = await ranked
            .OrderByDescending(r => r.Score).ThenByDescending(r => r.Post.Id)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var result = page.ToPage(rows, r => new PopularFeedCursor(r.Score, r.Post.Id));
        return new CursorPage<Post>([.. result.Items.Select(r => r.Post)], result.NextCursor);
    }
}
