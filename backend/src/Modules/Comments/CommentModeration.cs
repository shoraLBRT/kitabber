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
/// The decisions of the review queue on comments (E15-08, ADR-0172), over the table <c>comments</c>: the reads
/// past the filter that hides a held comment, and the sanctions on comments (E15-04b, ADR-0225). Approving a comment held when written announces it now, with the event
/// and the real-time message it would have had then.
/// </summary>
internal sealed class CommentModeration(
    CommentsDbContext db,
    IModuleOutbox<CommentsDbContext> outbox,
    IPostDirectory posts,
    IBlogDirectory blogs,
    IBlockList blocks,
    IRealtimePublisher realtime,
    PopularCommentsCache popular,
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

        // A reply whose comment went while it waited has no place in the tree left: it stays hidden, deleted. A guest
        // comment the post's author deleted stays as a mark the bridge knows (#232), but is gone all the same.
        if (comment.ParentId is { } above
            && !await db.Comments.IgnoreQueryFilters().AnyAsync(
                c => c.Id == above && !(c.Kind == CommentKind.Guest && c.DeletedAt != null && c.ModeratedAt == null), ct))
        {
            comment.Delete(time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return false;
        }

        // One hidden with its thread meanwhile (ADR-0225) is not shown yet, so no one is told of it.
        var announce = comment.HeldWhenWritten && comment.HiddenAt is null;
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
        var thread = await CommentTree.ThreadAsync(db, comment, ct);
        db.Comments.RemoveRange(CommentTree.Delete(thread, comment.Id, now));
        // A stub keeps no attachments (ADR-0139); a removed comment takes its own with it (the foreign key cascades).
        if (comment.IsDeleted)
        {
            db.Attachments.RemoveRange(await db.Attachments.Where(a => a.CommentId == comment.Id).ToListAsync(ct));
        }

        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<GuestErasure> EraseGuestAsync(Guid commentId, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var comment = await db.Comments.IgnoreQueryFilters().SingleOrDefaultAsync(c => c.Id == commentId, ct);
        if (comment is null)
        {
            return GuestErasure.NotFound;
        }

        if (comment.Kind != CommentKind.Guest)
        {
            return GuestErasure.NotGuest;
        }

        if (comment.IsErasedGuest)
        {
            return GuestErasure.AlreadyErased;
        }

        comment.EraseGuest(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await popular.ForgetAsync(ct);
        return GuestErasure.Erased;
    }

    public async Task<IReadOnlyDictionary<Guid, ModeratedComment>> ReadAsync(
        IReadOnlyCollection<Guid> commentIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commentIds);
        if (commentIds.Count == 0)
        {
            return new Dictionary<Guid, ModeratedComment>();
        }

        var found = await db.Comments.IgnoreQueryFilters().AsNoTracking()
            .Where(c => commentIds.Contains(c.Id))
            .ToListAsync(cancellationToken);
        var mentions = await CommentMentions.ViewsAsync(
            blogs, found.Select(c => c.ModeratedText ?? c.Text), cancellationToken);
        return found.ToDictionary(c => c.Id, c => new ModeratedComment(
            c.Id,
            c.PostId,
            c.AuthorAccountId,
            CommentMentions.PlainText(c.ModeratedText ?? c.Text, mentions),
            c.IsDeleted && c.ModeratedAt is null,
            c.HeldAt is not null));
    }

    public Task<bool> TakeDownAsync(Guid commentId, CancellationToken cancellationToken) =>
        ChangeAsync(
            commentId,
            (_, comment) =>
            {
                if (comment.IsDeleted || comment.HeldAt is not null)
                {
                    return false;
                }

                comment.TakeDown(time.GetUtcNow());
                return true;
            },
            cancellationToken);

    public Task<bool> GiveBackAsync(Guid commentId, CancellationToken cancellationToken) =>
        ChangeAsync(
            commentId,
            (_, comment) =>
            {
                if (comment.ModeratedAt is null)
                {
                    return false;
                }

                comment.GiveBack();
                return true;
            },
            cancellationToken);

    public Task<bool> HideThreadAsync(Guid commentId, CancellationToken cancellationToken) =>
        ChangeAsync(
            commentId,
            (thread, comment) =>
            {
                if (comment.IsDeleted || comment.HeldAt is not null || comment.ThreadHiddenAt is not null)
                {
                    return false;
                }

                Comment.HideThread(thread, comment, time.GetUtcNow());
                return true;
            },
            cancellationToken);

    public Task<bool> ShowThreadAsync(Guid commentId, CancellationToken cancellationToken) =>
        ChangeAsync(
            commentId,
            (thread, comment) =>
            {
                if (comment.ThreadHiddenAt is null)
                {
                    return false;
                }

                // Its author may have deleted the account meanwhile and the replies' authors theirs: then there is nothing
                // to show, though the thread is no longer hidden.
                return Comment.ShowThread(thread, comment).Any(c => !c.IsDeleted);
            },
            cancellationToken);

    /// <summary>
    /// Keeps the comment <paramref name="commentId"/> as it is until the transaction ends, for a reply to it; <c>false</c>
    /// when it is gone, deleted or hidden.
    /// </summary>
    internal static async Task<bool> HoldInPlaceAsync(CommentsDbContext db, Guid commentId, CancellationToken ct) =>
        (await db.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM comments.comments
            WHERE id = {commentId} AND deleted_at IS NULL AND hidden_at IS NULL AND held_at IS NULL
            FOR KEY SHARE
            """).ToListAsync(ct)).Count == 1;

    // A change of a sanction, on the whole thread locked first: the author's edit, a deletion or a reply under way ends
    // before the thread is read, and what comes after finds the comment changed.
    private async Task<bool> ChangeAsync(
        Guid commentId, Func<IReadOnlyList<Comment>, Comment, bool> change, CancellationToken ct)
    {
        var at = await db.Comments.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Id == commentId)
            .Select(c => new { c.PostId, c.Path })
            .SingleOrDefaultAsync(ct);
        if (at is null)
        {
            return false;
        }

        var root = at.Path.Split(CommentPath.Separator)[0];
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync(
            $"""
            SELECT id FROM comments.comments
            WHERE post_id = {at.PostId} AND starts_with(path, {root})
            ORDER BY path
            FOR UPDATE
            """,
            ct);
        var thread = await db.Comments.IgnoreQueryFilters()
            .Where(c => c.PostId == at.PostId && c.Path.StartsWith(root))
            .OrderBy(c => c.Path)
            .ToListAsync(ct);
        var comment = thread.SingleOrDefault(c => c.Id == commentId);
        var shown = thread.Where(c => c.PinnedAt is not null && c.HiddenAt is null).ToList();
        if (comment is null)
        {
            return false;
        }

        var changed = change(thread, comment);
        // One pinned comment per post (ADR-0167): a pin that comes back gives way to the one put meanwhile.
        if (thread.FirstOrDefault(c => c.PinnedAt is not null && c.HiddenAt is null && !shown.Contains(c)) is { } pinned
            && await db.Comments.AnyAsync(c => c.PostId == at.PostId && c.Id != pinned.Id && c.PinnedAt != null, ct))
        {
            pinned.Unpin();
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await popular.ForgetAsync(ct);
        return changed;
    }

    private Task<Comment?> HeldAsync(Guid commentId, CancellationToken ct) =>
        db.Comments.IgnoreQueryFilters()
            .SingleOrDefaultAsync(c => c.Id == commentId && c.HeldAt != null && c.DeletedAt == null, ct);
}
