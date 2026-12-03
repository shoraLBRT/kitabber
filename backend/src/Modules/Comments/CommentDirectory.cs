using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Reactions.Contracts;

namespace Platform.Modules.Comments;

/// <summary><see cref="ICommentDirectory"/> over the schema <c>comments</c> (ADR-0061, ADR-0062).</summary>
internal sealed class CommentDirectory(
    CommentsDbContext db, IPostDirectory posts, ILikeCounts likes, IReactionRatings ratings, IBlogDirectory blogs)
    : ICommentDirectory
{
    public async Task<CommentSummary?> FindShownAsync(Guid commentId, CancellationToken cancellationToken)
    {
        var comment = await db.Comments.AsNoTracking()
            .Where(c => c.Id == commentId && c.DeletedAt == null)
            .Select(c => new CommentSummary(c.Id, c.PostId, c.Kind == CommentKind.Guest ? null : c.AuthorAccountId))
            .SingleOrDefaultAsync(cancellationToken);
        return comment is not null && await posts.FindPublishedAsync(comment.PostId, cancellationToken) is not null
            ? comment
            : null;
    }

    // Five queries for any page (ADR-0062, ADR-0081): the likes and the ratings of the posts' comments, the earliest
    // shown comment of each post, the rated ones that are still shown, and the text of the chosen ones the earliest did
    // not bring. Ratings are never negative, so an unrated comment never beats the earliest one.
    public async Task<IReadOnlyDictionary<Guid, BestComment>> BestShownAsync(
        IReadOnlyCollection<Guid> postIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(postIds);
        var ids = postIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, BestComment>();
        }

        var counts = await likes.CommentLikesAsync(ids, cancellationToken);
        var rated = await ratings.CommentRatingsAsync(ids, cancellationToken);
        var shown = db.Comments.AsNoTracking().Where(c => ids.Contains(c.PostId) && c.DeletedAt == null);
        var earliest = await shown
            .GroupBy(c => c.PostId)
            .Select(g => g.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).First())
            .ToListAsync(cancellationToken);
        var ratedIds = rated.Keys.ToList();
        var candidates = ratedIds.Count == 0
            ? []
            : await shown
                .Where(c => ratedIds.Contains(c.Id))
                .Select(c => new BestCandidate(c.Id, c.PostId, c.CreatedAt))
                .ToListAsync(cancellationToken);

        var chosen = BestComments.Pick(
            [.. earliest.Select(c => new BestCandidate(c.Id, c.PostId, c.CreatedAt)), .. candidates], rated);
        var loaded = earliest.ToDictionary(c => c.Id);
        var missing = chosen.Values.Select(c => c.Id).Where(id => !loaded.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            foreach (var comment in await shown.Where(c => missing.Contains(c.Id)).ToListAsync(cancellationToken))
            {
                loaded[comment.Id] = comment;
            }
        }

        // The excerpt is plain text: a mention is written as the blog's name (ADR-0165).
        var mentions = await CommentMentions.ViewsAsync(
            blogs, chosen.Values.Where(c => loaded.ContainsKey(c.Id)).Select(c => loaded[c.Id].Text), cancellationToken);

        // A chosen comment deleted between the queries is left out: the card shows no block rather than a stub.
        return chosen.Values
            .Where(c => loaded.ContainsKey(c.Id))
            .Select(c => loaded[c.Id])
            .ToDictionary(c => c.PostId, c => new BestComment(
                c.Id,
                c.PostId,
                c.Kind == CommentKind.Guest ? null : c.AuthorAccountId,
                c.Kind == CommentKind.Guest ? c.GuestName : null,
                BestComments.Excerpt(CommentMentions.PlainText(c.Text, mentions)),
                counts.GetValueOrDefault(c.Id),
                c.CreatedAt));
    }

    // One grouped query over the tree index, which starts with the post id (E08-05, ADR-0086).
    public async Task<IReadOnlyDictionary<Guid, int>> ShownCountsAsync(
        IReadOnlyCollection<Guid> postIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(postIds);
        var ids = postIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, int>();
        }

        return await db.Comments.AsNoTracking()
            .Where(c => ids.Contains(c.PostId) && c.DeletedAt == null)
            .GroupBy(c => c.PostId)
            .Select(g => new { PostId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.PostId, g => g.Count, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, Guid>> AuthorsAsync(
        IReadOnlyCollection<Guid> commentIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commentIds);
        var ids = commentIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, Guid>();
        }

        return await db.Comments.AsNoTracking()
            .Where(c => ids.Contains(c.Id) && c.Kind == CommentKind.Native && c.AuthorAccountId != null)
            .ToDictionaryAsync(c => c.Id, c => c.AuthorAccountId!.Value, cancellationToken);
    }
}
