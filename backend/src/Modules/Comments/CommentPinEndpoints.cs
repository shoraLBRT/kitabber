using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Comments;

/// <summary>
/// <c>/api/v1/comments/{id}/pin</c> (E09-12, FR-COMMENT, ADR-0167): the post's author pins a comment under the post at
/// the top of its comments and takes the pin off. A post has one pinned comment: pinning another one unpins the previous
/// one. The post's author is known through <see cref="IPostDirectory"/>, never from the Posts module's tables. Both
/// answer 204; the tree read next puts the pinned comment first, marked <c>pinned</c>.
/// </summary>
public sealed class CommentPinEndpoints : IApiEndpoints
{
    public const string NotPostAuthorCode = "comments.not_post_author";
    public const string NotTopLevelCode = "comments.pin_not_top_level";
    public const string DeletedCode = "comments.pin_deleted";

    public void MapV1(IEndpointRouteBuilder v1)
    {
        var comments = v1.MapGroup("/comments").WithTags("Comments");
        comments.MapPut("/{id:guid}/pin", PinAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("PinComment")
            .WithSummary("Pins a comment under the post at the top of its comments, unpinning the previous one");
        comments.MapDelete("/{id:guid}/pin", UnpinAsync)
            .AllowedWhileRestricted("Unpinning removes one's own pin.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
            .WithName("UnpinComment")
            .WithSummary("Takes the pin off a comment of the post's author's post");
    }

    private static async Task<IResult> PinAsync(
        Guid id,
        ClaimsPrincipal user,
        CommentsDbContext db,
        IPostDirectory posts,
        TimeProvider time,
        CancellationToken ct)
    {
        if (CommentEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var comment = await db.Comments.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (comment is null)
        {
            return ApiProblems.NotFound(CommentEndpoints.CommentNotFoundCode);
        }

        if (await posts.FindPublishedAsync(comment.PostId, ct) is not { } post)
        {
            return await CommentEndpoints.PostMissingAsync(posts, comment.PostId, CommentEndpoints.CommentNotFoundCode, ct);
        }

        if (post.AuthorAccountId != account)
        {
            return ApiProblems.Forbidden(NotPostAuthorCode, "Закрепить комментарий может только автор поста.");
        }

        switch (CommentRules.PinProblem(comment))
        {
            case CommentPin.NotTopLevel:
                return ApiProblems.Conflict(NotTopLevelCode, "Закрепить можно только комментарий к самому посту.");
            case CommentPin.Deleted:
                return ApiProblems.Conflict(DeletedCode, "Удалённый комментарий не закрепляется.");
        }

        if (comment.PinnedAt is null)
        {
            // One pinned comment per post: the previous one loses its pin in the same change.
            var previous = await db.Comments
                .Where(c => c.PostId == comment.PostId && c.Id != comment.Id && c.PinnedAt != null)
                .ToListAsync(ct);
            previous.ForEach(c => c.Unpin());
            comment.Pin(time.GetUtcNow());
            if (!await db.TrySaveAsync(ct))
            {
                return ApiProblems.NotFound(CommentEndpoints.CommentNotFoundCode);
            }
        }

        return TypedResults.NoContent();
    }

    private static async Task<IResult> UnpinAsync(
        Guid id,
        ClaimsPrincipal user,
        CommentsDbContext db,
        IPostDirectory posts,
        CancellationToken ct)
    {
        if (CommentEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var comment = await db.Comments.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (comment is null)
        {
            return ApiProblems.NotFound(CommentEndpoints.CommentNotFoundCode);
        }

        if (await posts.FindPublishedAsync(comment.PostId, ct) is not { } post)
        {
            return await CommentEndpoints.PostMissingAsync(posts, comment.PostId, CommentEndpoints.CommentNotFoundCode, ct);
        }

        if (post.AuthorAccountId != account)
        {
            return ApiProblems.Forbidden(NotPostAuthorCode, "Открепить комментарий может только автор поста.");
        }

        if (comment.PinnedAt is not null)
        {
            comment.Unpin();
            if (!await db.TrySaveAsync(ct))
            {
                return ApiProblems.NotFound(CommentEndpoints.CommentNotFoundCode);
            }
        }

        return TypedResults.NoContent();
    }
}
