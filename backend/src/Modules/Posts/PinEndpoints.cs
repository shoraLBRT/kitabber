using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// <c>/api/v1/posts/{id}/pin</c> (E04-07, FR-PROFILE, ADR-0126): the author pins their published post at the top of
/// their personal blog and takes the pin off. A blog has one pinned post: pinning another one unpins the previous one.
/// Both answer with the post, whose <c>pinnedAt</c> says whether it is pinned; the blog's feed shows it first.
/// </summary>
public sealed class PinEndpoints : IApiEndpoints
{
    public const string NotPublishedCode = "posts.pin_not_published";
    public const string NotOwnBlogCode = "posts.pin_not_own_blog";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var posts = v1.MapGroup("/posts").WithTags("Posts");
        posts.MapPut("/{id:guid}/pin", PinAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .Produces<PostView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("PinPost")
            .WithSummary("Pins the author's published post at the top of their blog, unpinning the previous one");
        posts.MapDelete("/{id:guid}/pin", UnpinAsync)
            .AllowedWhileRestricted("Unpinning removes one's own pin.")
            .RequireAuthorization()
            .Produces<PostView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("UnpinPost")
            .WithSummary("Takes the pin off the author's post");
    }

    private static async Task<IResult> PinAsync(
        Guid id,
        ClaimsPrincipal user,
        PostsDbContext db,
        IBlogDirectory blogs,
        ILegalBlocks legalBlocks,
        IMediaLibrary media,
        FeedPageCache feed,
        TimeProvider time,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (post is null)
        {
            return ApiProblems.NotFound(PostEndpoints.PostNotFoundCode);
        }

        switch (PostRules.PinRefusalOf(post, account, await blogs.FindAsync(post.BlogId, ct)))
        {
            case PinRefusal.NotFound:
                return ApiProblems.NotFound(PostEndpoints.PostNotFoundCode);
            case PinRefusal.NotAuthor:
                return ApiProblems.Forbidden(PostEndpoints.NotAuthorCode, "Only the author pins a post.");
            case PinRefusal.NotPublished:
                return ApiProblems.Conflict(NotPublishedCode, "Only a published post is pinned.");
            case PinRefusal.NotOwnBlog:
                return ApiProblems.Forbidden(NotOwnBlogCode, "A post is pinned only in its author's personal blog.");
        }

        if (post.PinnedAt is null)
        {
            // One pinned post per blog: the previous one loses its pin in the same change.
            var previous = await db.Posts
                .Where(p => p.BlogId == post.BlogId && p.Id != post.Id && p.PinnedAt != null)
                .ToListAsync(ct);
            previous.ForEach(p => p.Unpin());
            post.Pin(time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            await feed.InvalidateAsync(ct);
        }

        return TypedResults.Ok(await PostEndpoints.ViewAsync(post, db, media, blogs, legalBlocks, ct));
    }

    private static async Task<IResult> UnpinAsync(
        Guid id,
        ClaimsPrincipal user,
        PostsDbContext db,
        IMediaLibrary media,
        IBlogDirectory blogs,
        ILegalBlocks legalBlocks,
        FeedPageCache feed,
        CancellationToken ct)
    {
        if (PostEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (post is null || !PostRules.MaySee(post, account))
        {
            return ApiProblems.NotFound(PostEndpoints.PostNotFoundCode);
        }

        if (!PostRules.MayChange(post, account))
        {
            return ApiProblems.Forbidden(PostEndpoints.NotAuthorCode, "Only the author unpins a post.");
        }

        if ((await blogs.FindAsync(post.BlogId, ct))?.Kind == BlogKind.Topic)
        {
            // A pin at the top of a topic is the topic moderators' (E11-09, ADR-0186): /moderation/posts/{id}/topic-pin.
            return ApiProblems.Forbidden(NotOwnBlogCode, "A post pinned in a topic is unpinned by its moderators.");
        }

        if (post.PinnedAt is not null)
        {
            post.Unpin();
            await db.SaveChangesAsync(ct);
            await feed.InvalidateAsync(ct);
        }

        return TypedResults.Ok(await PostEndpoints.ViewAsync(post, db, media, blogs, legalBlocks, ct));
    }
}
