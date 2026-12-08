using Microsoft.EntityFrameworkCore;

namespace Platform.Modules.Comments;

/// <summary>
/// The reads of the comment tree (ADR-0048). Each is one SQL query over <see cref="CommentsDbContext.TreeIndex"/>,
/// ordered by the path: depth first, a parent before its replies, older siblings first.
/// </summary>
public static class CommentTree
{
    /// <summary>Every comment under <paramref name="postId"/>.</summary>
    public static IQueryable<Comment> OfPost(CommentsDbContext db, Guid postId)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Comments.AsNoTracking()
            .Where(c => c.PostId == postId)
            .OrderBy(c => c.Path);
    }

    /// <summary>
    /// The branch of <paramref name="commentId"/>: that comment first, then every reply under it at any depth. Empty when
    /// there is no such comment. The root's path is found in the same query, by joining the table to itself.
    /// </summary>
    public static IQueryable<Comment> Branch(CommentsDbContext db, Guid commentId)
    {
        ArgumentNullException.ThrowIfNull(db);
        return from root in db.Comments.AsNoTracking()
               where root.Id == commentId
               from comment in db.Comments.AsNoTracking()
               where comment.PostId == root.PostId && comment.Path.StartsWith(root.Path)
               orderby comment.Path
               select comment;
    }

    /// <summary>
    /// <paramref name="ordered"/>, comments in the order of the tree, without the stubs left with nothing under them
    /// (ADR-0059, ADR-0225): a comment a moderator deleted stays stored for the undo, and so does each stub above a comment
    /// deleted or hidden this way, but a stub stands in the tree only while it holds the place of a reply shown.
    /// </summary>
    public static List<Comment> WithoutEmptyStubs(IReadOnlyList<Comment> ordered)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        var kept = new List<Comment>(ordered.Count);
        // From the last one up: what stays right after a comment is under it when it is deeper.
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            if (!ordered[i].IsDeleted || (kept.Count > 0 && kept[^1].Depth > ordered[i].Depth))
            {
                kept.Add(ordered[i]);
            }
        }

        kept.Reverse();
        return kept;
    }

    /// <summary>
    /// The comments that have a place in the tree as readers see it: each shown one and each stub over a reply shown, as
    /// <see cref="WithoutEmptyStubs"/> leaves them, for a read that does not load the thread.
    /// </summary>
    public static IQueryable<Comment> InPlace(CommentsDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Comments.Where(c => c.DeletedAt == null
            || db.Comments.Any(r => r.PostId == c.PostId && r.DeletedAt == null && r.Path.StartsWith(c.Path)));
    }

    /// <summary>
    /// Every comment of the top comment's thread <paramref name="comment"/> stands in, in the order of the tree, for a
    /// deletion: with those a moderator deleted or hid, which keep their place for the undo (ADR-0225), and without the
    /// held ones, whose approval finds their place gone (ADR-0172).
    /// </summary>
    public static Task<List<Comment>> ThreadAsync(CommentsDbContext db, Comment comment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(comment);
        var root = comment.Path.Split(CommentPath.Separator)[0];
        return db.Comments.IgnoreQueryFilters()
            .Where(c => c.PostId == comment.PostId && c.Path.StartsWith(root) && c.HeldAt == null)
            .OrderBy(c => c.Path)
            .ToListAsync(ct);
    }

    /// <summary>
    /// What a read shows of <paramref name="ordered"/>, comments in the order of the tree (ADR-0054): those at most
    /// <paramref name="levels"/> levels deeper than <paramref name="start"/> — 0, the post, for a tree; the first
    /// comment's depth for a branch — each with the number of replies under it at any depth, the hidden ones too.
    /// <c>null</c> levels show everything. One pass counts the replies: they are the comments after it that are deeper.
    /// </summary>
    public static IReadOnlyList<ShownComment> Shown(IReadOnlyList<Comment> ordered, int start, int? levels)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        var replies = new int[ordered.Count];
        var open = new Stack<int>();
        for (var i = 0; i < ordered.Count; i++)
        {
            while (open.Count > 0 && ordered[open.Peek()].Depth >= ordered[i].Depth)
            {
                open.Pop();
            }

            foreach (var ancestor in open)
            {
                replies[ancestor]++;
            }

            open.Push(i);
        }

        var deepest = levels is { } most ? start + most : int.MaxValue;
        return [.. ordered.Select((c, i) => new ShownComment(c, replies[i])).Where(s => s.Comment.Depth <= deepest)];
    }

    /// <summary>
    /// Deletes <paramref name="commentId"/> from <paramref name="thread"/>, the comments of its thread in the order of
    /// the tree (E09-05, ADR-0059), and gives the comments to remove from the database. A comment with replies stays as
    /// their stub (<see cref="Comment.Delete"/>) and nothing is removed; one without replies is removed, and so is each
    /// stub above it that is left with no replies, so a stub never stands over an empty place. A reply a moderator deleted
    /// or hid counts as one: it may come back to its place (ADR-0225).
    /// </summary>
    public static IReadOnlyList<Comment> Delete(IReadOnlyList<Comment> thread, Guid commentId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(thread);
        var at = thread.Select((c, i) => (c, i)).Single(x => x.c.Id == commentId).i;
        if (Under(thread, at).Any())
        {
            thread[at].Delete(now);
            return [];
        }

        return WithEmptyStubsAbove(thread, at, [thread[at]]);
    }

    /// <summary>
    /// Deletes <paramref name="commentId"/> with every reply under it from <paramref name="thread"/>, the comments of its
    /// thread in the order of the tree (E09-13, ADR-0184), and gives the comments to remove from the database: the
    /// comment, its replies at any depth, and each stub above it that is left with no replies (ADR-0059).
    /// </summary>
    public static IReadOnlyList<Comment> DeleteThread(IReadOnlyList<Comment> thread, Guid commentId)
    {
        ArgumentNullException.ThrowIfNull(thread);
        var at = thread.Select((c, i) => (c, i)).Single(x => x.c.Id == commentId).i;
        return WithEmptyStubsAbove(thread, at, [thread[at], .. Under(thread, at)]);
    }

    // The comments `removed` from under the comment at `at` and up, with each stub above it they leave with no replies.
    private static List<Comment> WithEmptyStubsAbove(IReadOnlyList<Comment> thread, int at, List<Comment> removed)
    {
        var byId = thread.ToDictionary(c => c.Id);
        for (var parentId = thread[at].ParentId; parentId is { } id && byId.TryGetValue(id, out var parent);)
        {
            var index = thread.Select((c, i) => (c, i)).Single(x => x.c.Id == id).i;
            // A stub a moderator made may become the comment again (ADR-0225).
            if (!parent.IsDeleted || parent.ModeratedAt is not null || Under(thread, index).Any(c => !removed.Contains(c)))
            {
                break;
            }

            removed.Add(parent);
            parentId = parent.ParentId;
        }

        return removed;
    }

    // The replies under the comment at `at`, at any depth: the deeper comments right after it.
    private static IEnumerable<Comment> Under(IReadOnlyList<Comment> ordered, int at) =>
        ordered.Skip(at + 1).TakeWhile(c => c.Depth > ordered[at].Depth);

    /// <summary>
    /// The threads of a post's <paramref name="shown"/> comments, in the order of the tree — each comment under the
    /// post with the replies after it — put in the order of <paramref name="sort"/> (E09-04, ADR-0058). The replies
    /// inside a thread keep the order of the tree. <see cref="CommentSort.Popular"/>: the highest rated first (E10-05,
    /// ADR-0081; a comment missing in <paramref name="ratings"/> has zero), then the most replies, then the older;
    /// <see cref="CommentSort.Date"/>: the newest first. The thread of the pinned comment (E09-12, ADR-0167) comes first
    /// in either order and only there.
    /// </summary>
    public static IReadOnlyList<ShownComment> Sorted(
        IReadOnlyList<ShownComment> shown, CommentSort sort, IReadOnlyDictionary<Guid, int>? ratings = null)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ratings ??= new Dictionary<Guid, int>();
        var threads = new List<List<ShownComment>>();
        foreach (var comment in shown)
        {
            if (comment.Comment.Depth == 1 || threads.Count == 0)
            {
                threads.Add([]);
            }

            threads[^1].Add(comment);
        }

        var ordered = sort == CommentSort.Date
            ? threads
                .OrderByDescending(t => t[0].Comment.CreatedAt)
                .ThenByDescending(t => t[0].Comment.Path, StringComparer.Ordinal)
            : threads
                .OrderByDescending(t => ratings.GetValueOrDefault(t[0].Comment.Id))
                .ThenByDescending(t => t[0].Replies)
                .ThenBy(t => t[0].Comment.CreatedAt)
                .ThenBy(t => t[0].Comment.Path, StringComparer.Ordinal);
        // The pinned thread leads in either order and is not repeated (E09-12, ADR-0167); the later pin wins.
        var pinned = threads
            .Where(t => t[0].Comment.Depth == 1 && t[0].Comment.PinnedAt is not null)
            .MaxBy(t => t[0].Comment.PinnedAt);
        return pinned is null
            ? [.. ordered.SelectMany(t => t)]
            : [.. pinned, .. ordered.Where(t => t != pinned).SelectMany(t => t)];
    }
}

/// <summary>The order of the comments under a post (FR-COMMENT, ADR-0058).</summary>
public enum CommentSort
{
    /// <summary>«Популярные»: the highest rated threads first, then the most replies, then the older.</summary>
    Popular,

    /// <summary>«По дате»: the newest threads first.</summary>
    Date,
}

/// <summary>A comment a read shows, with the number of replies under it at any depth.</summary>
/// <param name="Comment">The comment.</param>
/// <param name="Replies">Every reply under it, at any depth, shown or not.</param>
public sealed record ShownComment(Comment Comment, int Replies);
