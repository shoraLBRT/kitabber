using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Preferences.Contracts;
using Platform.Realtime;

namespace Platform.Modules.Comments;

/// <summary>
/// The decisions of the review queue on comments (E15-08, ADR-0172), over the table <c>comments</c>: the only reads
/// past the filter that hides a held comment. Approving a comment held when written announces it now, with the event
/// and the real-time message it would have had then.
/// </summary>
internal sealed class CommentModeration(
    CommentsDbContext db,
    IModuleOutbox<CommentsDbContext> outbox,
    IPostDirectory posts,
    IBlogDirectory blogs,
    IBlockList blocks,
    IRealtimePublisher realtime,
    ILogger<CommentModeration> logger,
    TimeProvider time) : ICommentModeration
{
    public async Task<bool> ApproveAsync(Guid commentId, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        if (await HeldAsync(commentId, ct) is not { } comment)
        {
            return false;
        }

        // A reply whose comment went while it waited has no place in the tree left: it stays hidden, deleted.
        if (comment.ParentId is { } above
            && !await db.Comments.IgnoreQueryFilters().AnyAsync(c => c.Id == above, ct))
        {
            comment.Delete(time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return false;
        }

        var announce = comment.HeldWhenWritten;
        comment.Release();
        var post = announce ? await posts.FindPublishedAsync(comment.PostId, ct) : null;
        if (post is not null && comment.AuthorAccountId is { } author)
        {
            var parent = comment.ParentId is { } parentId
                ? await db.Comments.AsNoTracking().SingleOrDefaultAsync(c => c.Id == parentId, ct)
                : null;
            var mentioned = await CommentMentions.RecipientsAsync(
                blogs, blocks, author, CommentMentions.Notified(comment.Text), ct);
            await outbox.Publish(
                new CommentPosted(
                    comment.Id,
                    comment.PostId,
                    post.AuthorAccountId,
                    author,
                    parent?.Id,
                    parent?.AuthorAccountId,
                    mentioned,
                    time.GetUtcNow()),
                ct);
        }

        await db.SaveChangesAsync(ct);
        if (post is not null)
        {
            await CommentEvents.PublishPostedAsync(realtime, logger, comment, ct);
        }

        return true;
    }

    public async Task<bool> RejectAsync(Guid commentId, CancellationToken cancellationToken)
    {
        if (await HeldAsync(commentId, cancellationToken) is not { } comment)
        {
            return false;
        }

        // It stays held: deleted and hidden alike, it never shows up as the stub of replies it does not have.
        comment.Delete(time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> DeleteAsync(Guid commentId, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var comment = await db.Comments.IgnoreQueryFilters()
            .SingleOrDefaultAsync(c => c.Id == commentId && c.DeletedAt == null, ct);
        if (comment is null)
        {
            return false;
        }

        if (comment.HeldAt is not null)
        {
            return await RejectAsync(commentId, ct);
        }

        // As the author's deletion (ADR-0059): its thread holds the stubs above it and the replies under it.
        var now = time.GetUtcNow();
        var root = comment.Path.Split(CommentPath.Separator)[0];
        var thread = await db.Comments
            .Where(c => c.PostId == comment.PostId && c.Path.StartsWith(root))
            .OrderBy(c => c.Path)
            .ToListAsync(ct);
        db.Comments.RemoveRange(CommentTree.Delete(thread, comment.Id, now));
        // A stub keeps no attachments (ADR-0139); a removed comment takes its own with it (the foreign key cascades).
        if (comment.IsDeleted)
        {
            db.Attachments.RemoveRange(await db.Attachments.Where(a => a.CommentId == comment.Id).ToListAsync(ct));
        }

        await db.SaveChangesAsync(ct);
        return true;
    }

    private Task<Comment?> HeldAsync(Guid commentId, CancellationToken ct) =>
        db.Comments.IgnoreQueryFilters()
            .SingleOrDefaultAsync(c => c.Id == commentId && c.HeldAt != null && c.DeletedAt == null, ct);
}
