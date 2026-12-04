using Microsoft.EntityFrameworkCore;

namespace Platform.Modules.Posts;

/// <summary>
/// The post the editorial staff pinned at the top of the main feeds, «Свежее» and «Популярное» (E07-14, ADR-0194): it
/// leads the first page of each, marked <see cref="FeedPostView.Pinned"/>, whatever its date, score or rating, and is
/// not repeated among the other posts on any page. Only a published post that is not a repost is shown; a pin kept on a
/// post taken off shows nothing.
/// </summary>
internal static class HomePins
{
    /// <summary>The pinned post, if one is shown.</summary>
    public static Task<Post?> FindAsync(PostsDbContext db, CancellationToken ct) =>
        db.Posts.AsNoTracking()
            .Where(p => p.HomePinnedAt != null
                && p.Status == PostStatus.Published
                && p.PublishedAt != null
                && p.RepostOfPostId == null)
            .OrderByDescending(p => p.HomePinnedAt)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// <paramref name="rows"/> of a page with the pinned post before them on the first page (no cursor yet).
    /// </summary>
    public static IReadOnlyList<Post> Lead(IReadOnlyList<Post> rows, Post? pinned, bool firstPage) =>
        pinned is not null && firstPage ? [pinned, .. rows] : rows;

    /// <summary>The feed views with the pinned post's marked <see cref="FeedPostView.Pinned"/>.</summary>
    public static IReadOnlyList<FeedPostView> Mark(IReadOnlyList<FeedPostView> views, Post? pinned) =>
        pinned is null ? views : [.. views.Select(v => v.Post.Id == pinned.Id ? v with { Pinned = true } : v)];
}
