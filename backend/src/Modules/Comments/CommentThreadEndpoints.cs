using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Messaging;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Comments;

/// <summary>
/// <c>DELETE /api/v1/comments/{id}/thread</c> (E09-13, FR-COMMENT, ADR-0184): the post's author deletes a comment under
/// the post together with every reply under it, at any depth; a stub above it left with no replies goes too
/// (ADR-0059). Nothing stays in its place. The deletion is announced by <see cref="CommentThreadDeleted"/> in the same
/// transaction: the moderators' journal records it and the authors of the deleted comments are notified. The post's
/// author is known through <see cref="IPostDirectory"/>, never from the Posts module's tables.
/// </summary>
public sealed class CommentThreadEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/comments").WithTags("Comments")
            .MapDelete("/{id:guid}/thread", DeleteThreadAsync)
            .RequiresUnrestrictedAccount()
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("DeleteCommentThread")
            .WithSummary("Deletes a comment under the post's author's post together with every reply under it");
    }

    private static async Task<IResult> DeleteThreadAsync(
        Guid id,
        ClaimsPrincipal user,
        CommentsDbContext db,
        IModuleOutbox<CommentsDbContext> outbox,
        IPostDirectory posts,
        TimeProvider time,
        CancellationToken ct)
    {
        if (CommentEndpoints.AccountOf(user) is not { } account)
        {
            return TypedResults.Unauthorized();
        }

        var comment = await db.Comments.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (comment is null || await posts.FindPublishedAsync(comment.PostId, ct) is not { } post)
        {
            return ApiProblems.NotFound(CommentEndpoints.CommentNotFoundCode);
        }

        if (post.AuthorAccountId != account)
        {
            return ApiProblems.Forbidden(
                CommentPinEndpoints.NotPostAuthorCode, "Удалить ветку может только автор поста.");
        }

        // Its thread holds every comment the deletion may touch: the stubs above it and the replies under it. A held
        // reply stays out of reads and of this one; a moderator's approval finds its place gone (CommentModeration).
        var root = comment.Path.Split(CommentPath.Separator)[0];
        var thread = await db.Comments
            .Where(c => c.PostId == comment.PostId && c.Path.StartsWith(root))
            .OrderBy(c => c.Path)
            .ToListAsync(ct);
        var removed = CommentTree.DeleteThread(thread, comment.Id);
        var deleted = removed.Where(c => !c.IsDeleted).ToList();
        db.Comments.RemoveRange(removed);
        await outbox.Publish(
            new CommentThreadDeleted(
                comment.Id,
                comment.PostId,
                account,
                [.. deleted
                    .Select(c => c.AuthorAccountId)
                    .OfType<Guid>()
                    .Where(author => author != account)
                    .Distinct()],
                deleted.Count,
                time.GetUtcNow()),
            ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }
}
