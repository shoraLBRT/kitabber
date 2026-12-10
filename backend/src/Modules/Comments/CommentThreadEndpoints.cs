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
/// (ADR-0059). Nothing stays in its place; a guest comment from Telegram stays only as a mark the bridge knows, so that it
/// is not carried again (#232). The deletion is announced by <see cref="CommentThreadDeleted"/> in the same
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
            .ProducesProblem(StatusCodes.Status451UnavailableForLegalReasons)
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

        var comment = await CommentTree.InPlace(db).SingleOrDefaultAsync(c => c.Id == id, ct);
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
            return ApiProblems.Forbidden(
                CommentPinEndpoints.NotPostAuthorCode, "Удалить ветку может только автор поста.");
        }

        // Its thread holds every comment the deletion may touch: the stubs above it and the replies under it. A held
        // reply stays out of reads and of this one; a moderator's approval finds its place gone (CommentModeration).
        var thread = await CommentTree.ThreadAsync(db, comment, ct);
        var removed = CommentTree.DeleteThread(thread, comment.Id);
        // Those a moderator deleted or hid go with their place, but their authors have been told already (ADR-0225).
        var deleted = removed.Where(c => !c.IsDeleted && c.HiddenAt is null).ToList();
        // A guest comment from Telegram (FR-TG-6, #232) stays as a deleted mark with no text and no place in the tree: the
        // bridge finds it by its number and carries it neither again nor with an edit made in Telegram.
        foreach (var guest in removed.Where(c => c.Kind == CommentKind.Guest))
        {
            guest.Delete(time.GetUtcNow());
        }

        db.Comments.RemoveRange(removed.Where(c => c.Kind != CommentKind.Guest));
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
        return await db.TrySaveAsync(ct)
            ? TypedResults.NoContent()
            : ApiProblems.NotFound(CommentEndpoints.CommentNotFoundCode);
    }
}
