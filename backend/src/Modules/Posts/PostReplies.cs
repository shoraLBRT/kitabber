using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Pagination;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>A page of the replies to a post (E07-10, ADR-0163).</summary>
/// <param name="Items">
/// The replies, newest first, each as the card of an embedded post (ADR-0160): only shown cards, the reader's black
/// list and what guests may not see already left out.
/// </param>
/// <param name="NextCursor">The cursor of the next page; <c>null</c> on the last one.</param>
/// <param name="Total">How many replies the reader may see in all, for «Ответы (N)».</param>
public sealed record PostRepliesPage(IReadOnlyList<EmbeddedPostView> Items, string? NextCursor, int Total);

/// <summary>
/// The rules of a reply post (E07-10, ADR-0163): what a reply may name, and the event of its first publication.
/// </summary>
internal static class PostReplies
{
    public const string NoTargetMessage = "Ответить постом можно только на опубликованный пост.";

    /// <summary>
    /// The post a new reply to <paramref name="id"/> answers: the post itself, or the original of a repost; <c>null</c>
    /// when it is missing, deleted or not published.
    /// </summary>
    public static async Task<Post?> TargetAsync(Guid id, PostsDbContext db, CancellationToken ct)
    {
        // The query filter of PostsDbContext leaves deleted posts out.
        var target = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (target?.RepostOfPostId is { } of)
        {
            target = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == of, ct);
        }

        return target is { Status: PostStatus.Published, RepostOfPostId: null } ? target : null;
    }

    /// <summary>
    /// The event of the first publication of <paramref name="reply"/> (ADR-0163): <c>null</c> for a post that replies to
    /// nothing, when the original is gone or not published now, and when the author replies to their own post.
    /// </summary>
    public static async Task<PostReplied?> RepliedAsync(Post reply, PostsDbContext db, CancellationToken ct)
    {
        if (reply.ReplyToPostId is not { } originalId || reply.PublishedAt is not { } at)
        {
            return null;
        }

        var author = await db.Posts.AsNoTracking()
            .Where(p => p.Id == originalId && p.Status == PostStatus.Published)
            .Select(p => (Guid?)p.AuthorAccountId)
            .SingleOrDefaultAsync(ct);
        return author is { } a && a != reply.AuthorAccountId
            ? new PostReplied(reply.Id, originalId, a, reply.AuthorAccountId, at)
            : null;
    }
}

/// <summary>
/// <c>GET /api/v1/posts/{id}/replies</c> (FR-POST, E07-10, ADR-0163): the published replies to a published post,
/// newest first, page by page with a cursor. The reader's exclusions (their black list, ADR-0091; what guests may not
/// see, ADR-0128) leave their authors out; a deleted or unpublished reply is not in the list.
/// </summary>
public sealed class PostReplyEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/posts").WithTags("Posts")
            .MapGet("/{id:guid}/replies", ListAsync)
            .Produces<PostRepliesPage>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPostReplies")
            .WithSummary("The published replies to a published post, newest first, page by page with a cursor");
    }

    private static async Task<IResult> ListAsync(
        Guid id,
        [AsParameters] PageQuery query,
        ClaimsPrincipal user,
        PostsDbContext db,
        IBlogDirectory blogs,
        IMediaLibrary media,
        IEnumerable<IFeedExclusionSource> exclusionSources,
        CancellationToken ct)
    {
        var page = query.ToRequest<FreshFeedCursor>();
        if (!await db.Posts.AnyAsync(
                p => p.Id == id && p.Status == PostStatus.Published && p.RepostOfPostId == null, ct))
        {
            return ApiProblems.NotFound(PostEndpoints.PostNotFoundCode);
        }

        var excluded = await ReaderExclusions.ForAsync(user, exclusionSources, ct);
        var authors = excluded.Authors.ToList();
        var hiddenBlogs = excluded.Blogs.ToList();
        var hiddenPosts = excluded.Posts.ToList();
        var replies = db.Posts.AsNoTracking()
            .Where(p => p.ReplyToPostId == id && p.Status == PostStatus.Published && p.PublishedAt != null)
            .Where(p => !authors.Contains(p.AuthorAccountId) && !hiddenBlogs.Contains(p.BlogId) && !hiddenPosts.Contains(p.Id));
        var total = await replies.CountAsync(ct);
        if (page.After is { } after)
        {
            replies = replies.Where(p => EF.Functions.LessThan(
                ValueTuple.Create(p.PublishedAt!.Value, p.Id), ValueTuple.Create(after.PublishedAt, after.Id)));
        }

        var rows = await replies
            .OrderByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id)
            .Take(page.FetchCount)
            .ToListAsync(ct);
        var result = page.ToPage(rows, p => new FreshFeedCursor(p.PublishedAt!.Value, p.Id));
        var found = result.Items.Count == 0
            ? []
            : await blogs.CardsAsync(
                [.. result.Items.Select(p => p.BlogId).Distinct()],
                [.. result.Items.Select(p => p.AuthorAccountId).Distinct()],
                ct);
        var blogsById = found.DistinctBy(c => c.Id).ToDictionary(c => c.Id);
        var personalByOwner = found
            .Where(c => c.Kind == BlogKind.Personal && c.OwnerAccountId is not null)
            .GroupBy(c => c.OwnerAccountId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        var covers = await PostImages.CoversAsync(result.Items.Select(PostEmbeds.ImageOf).OfType<Guid>(), media, ct);
        return TypedResults.Ok(new PostRepliesPage(
            [.. result.Items.Select(p => PostEmbeds.Card(p, blogsById, personalByOwner, covers))],
            result.NextCursor,
            total));
    }
}
