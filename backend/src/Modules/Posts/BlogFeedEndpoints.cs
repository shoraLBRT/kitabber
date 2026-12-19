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
/// <c>/api/v1/feeds/blogs/{blogId}</c> (FR-TOPIC, E11-01, ADR-0082): the published posts of one blog — a topic or a
/// personal blog — newest first, page by page with the cursor of the fresh feed (ADR-0043). Drafts and deleted posts
/// are never in it; a blog that does not exist is 404. A page read once is given from the cache like a page of the
/// fresh feed (E08-09, ADR-0080). The post the author pinned (E04-07, ADR-0126) comes first on the first page, marked
/// <c>pinned</c>, and is not repeated among the others. A personal blog also shows the posts its owner is the co-author of
/// (E07-13, ADR-0232).
/// </summary>
public sealed class BlogFeedEndpoints : IApiEndpoints
{
    public const string BlogNotFoundCode = "posts.blog_not_found";

    /// <summary>A guest asked for the posts tab of a hidden profile (E04-10, ADR-0128): signed-in readers only.</summary>
    public const string BlogHiddenCode = "posts.blog_hidden";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/feeds").WithTags("Feeds")
            .MapGet("/blogs/{blogId:guid}", GetAsync)
            .Produces<CursorPage<FeedPostView>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetBlogFeed")
            .WithSummary("The published posts of one blog or topic, newest first, page by page with a cursor")
            .WithDescription(
                "`origin` keeps only the posts carried over from Telegram (`telegram`) or written here (`native`).");
    }

    private static async Task<IResult> GetAsync(
        Guid blogId,
        [AsParameters] PageQuery query,
        string? origin,
        PostsDbContext db,
        IMediaLibrary media,
        IBlogDirectory blogs,
        ICommentDirectory comments,
        FeedPageCache cache,
        ClaimsPrincipal user,
        IEnumerable<IFeedExclusionSource> exclusionSources,
        CancellationToken ct)
    {
        var kept = PostOrigins.Parse(origin);
        var page = query.ToRequest<FreshFeedCursor>();
        // The posts tab of a hidden profile is for signed-in readers (ADR-0128); its posts may still be in the feeds.
        if (PostEndpoints.AccountOf(user) is null && (await blogs.GuestPrivacyAsync(ct)).HiddenBlogs.Contains(blogId))
        {
            return ApiProblems.Forbidden(BlogHiddenCode, "Профиль скрыт: его посты здесь видят только вошедшие.");
        }

        // A topic the administration hid has no page of its own (ADR-0176).
        if ((await blogs.HiddenTopicsAsync(ct)).Contains(blogId))
        {
            return ApiProblems.NotFound(BlogNotFoundCode);
        }

        // The reader's exclusions after the shared cache (ADR-0091). A topic the reader hid stays readable on its own
        // page (ADR-0119): only the other hidden blogs, the hidden posts and the blocked authors are left out there.
        if (await cache.GetOrReadAsync(
                PostOrigins.CacheName(FeedPageCache.BlogFeed(blogId), kept),
                page,
                token => ReadAsync(blogId, page, kept, db, media, blogs, comments, token),
                ct) is not { } result)
        {
            return ApiProblems.NotFound(BlogNotFoundCode);
        }

        var excluded = await ReaderExclusions.ForAsync(user, exclusionSources, ct);
        return TypedResults.Ok(await ReaderExclusions.ApplyAsync(
            result, excluded with { Blogs = [.. excluded.Blogs.Where(b => b != blogId)] }, db, ct));
    }

    // Null when the blog does not exist; such a read is not cached.
    private static async Task<CursorPage<FeedPostView>?> ReadAsync(
        Guid blogId,
        PageRequest<FreshFeedCursor> page,
        PostOrigin? origin,
        PostsDbContext db,
        IMediaLibrary media,
        IBlogDirectory blogs,
        ICommentDirectory comments,
        CancellationToken ct)
    {
        if (await blogs.FindAsync(blogId, ct) is not { } blog)
        {
            return null;
        }

        var published = db.Posts.AsNoTracking()
            .Where(p => p.BlogId == blogId && p.Status == PostStatus.Published && p.PublishedAt != null)
            .OfOrigin(origin)
            .WithShownOriginals(db);
        // The pinned post (E04-07, ADR-0126) leads the first page and is not among the posts by date on any page.
        var pinned = await published.Where(p => p.PinnedAt != null)
            .OrderByDescending(p => p.PinnedAt)
            .FirstOrDefaultAsync(ct);
        var posts = pinned is null ? published : published.Where(p => p.Id != pinned.Id);
        var newest = Newest(posts, page);
        if (blog is { Kind: BlogKind.Personal, OwnerAccountId: { } owner })
        {
            // Each half is read by its own index and cut to a page, so neither reads the whole blog. No post is in both:
            // the owner is the author of what is in their own blog, never its co-author.
            newest = newest.Concat(Newest(
                db.Posts.AsNoTracking().Where(p => p.CoAuthorAccountId == owner
                    && p.Status == PostStatus.Published && p.PublishedAt != null).OfOrigin(origin),
                page));
        }

        var rows = await newest
            .OrderByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var result = page.ToPage(rows, p => new FreshFeedCursor(p.PublishedAt!.Value, p.Id));
        var leading = pinned is not null && page.After is null ? pinned : null;
        var views = await FeedPostViews.BuildAsync(
            leading is null ? result.Items : [leading, .. result.Items], db, media, blogs, comments, ct);
        return new CursorPage<FeedPostView>(
            [.. views.Select(v => leading is not null && v.Post.Id == leading.Id ? v with { Pinned = true } : v)],
            result.NextCursor);
    }

    private static IQueryable<Post> Newest(IQueryable<Post> posts, PageRequest<FreshFeedCursor> page)
    {
        if (page.After is { } after)
        {
            posts = posts.Where(p => EF.Functions.LessThan(
                ValueTuple.Create(p.PublishedAt!.Value, p.Id), ValueTuple.Create(after.PublishedAt, after.Id)));
        }

        return posts.OrderByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id).Take(page.FetchCount);
    }
}
