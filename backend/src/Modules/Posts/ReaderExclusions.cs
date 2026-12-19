using System.Security.Claims;
using Platform.Http.Pagination;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// What a reader keeps out of the feeds (ADR-0089, ADR-0091): every registered <see cref="IFeedExclusionSource"/>
/// together. The shared feeds (fresh, popular, a blog's) are cached for everyone (ADR-0080), so the exclusions of one
/// reader are applied to a page after it is read from the cache and never cached themselves.
/// </summary>
public static class ReaderExclusions
{
    /// <summary>
    /// What the signed-in <paramref name="user"/> keeps out; for a guest, what no guest sees (ADR-0128: the posts of the
    /// hidden profiles that are not shown to everyone).
    /// </summary>
    public static async Task<FeedExclusions> ForAsync(
        ClaimsPrincipal user, IEnumerable<IFeedExclusionSource> sources, CancellationToken ct) =>
        PostEndpoints.AccountOf(user) is { } reader
            ? await ForAsync(reader, sources, ct)
            : await ForGuestAsync(sources, ct);

    /// <summary>What no guest sees, by every source (ADR-0128).</summary>
    public static async Task<FeedExclusions> ForGuestAsync(IEnumerable<IFeedExclusionSource> sources, CancellationToken ct)
    {
        var excluded = FeedExclusions.None;
        foreach (var source in sources)
        {
            excluded = excluded.Union(await source.ForGuestAsync(ct));
        }

        return excluded;
    }

    /// <summary>What <paramref name="reader"/> keeps out, by every source.</summary>
    public static async Task<FeedExclusions> ForAsync(
        Guid reader, IEnumerable<IFeedExclusionSource> sources, CancellationToken ct)
    {
        var excluded = FeedExclusions.None;
        foreach (var source in sources)
        {
            excluded = excluded.Union(await source.ForReaderAsync(reader, ct));
        }

        return excluded;
    }

    /// <summary>
    /// <see cref="Apply"/> that also hides the link cards leading to a repost of a post blocked by law (ADR-0191, #721):
    /// a source names only the post itself. Nothing is read when no block holds or the page has no link to a post.
    /// </summary>
    internal static async Task<CursorPage<FeedPostView>> ApplyAsync(
        CursorPage<FeedPostView> page, FeedExclusions excluded, PostsDbContext db, CancellationToken ct)
    {
        if (excluded.Unavailable.Count > 0)
        {
            var linked = page.Items
                .SelectMany(i => i.Original is { } original ? new[] { i.Post, original.Post } : [i.Post])
                .SelectMany(p => PostEmbeds.LinkedIdsOf(p.Body));
            var reposts = await PostEmbeds.RepostsAmongAsync(linked, db, ct);
            excluded = excluded with
            {
                Unavailable = PostEmbeds.WithReposts(excluded.Unavailable.ToHashSet(), reposts),
            };
        }

        return Apply(page, excluded);
    }

    /// <summary>
    /// <paramref name="page"/> without what <paramref name="excluded"/> names: the posts it hides, the posts of the blogs
    /// it hides and of the authors and co-authors (ADR-0232) it blocked, the best comment of a card when its author is blocked, and the cards of
    /// the embedded posts of the blocked authors and of those blocked by law (ADR-0191), which become placeholders (ADR-0160). The cursor
    /// stays the one of the whole page, so the next page follows the cached one and the feed neither repeats nor skips
    /// a post; a page may therefore come shorter than asked, even empty with a next cursor.
    /// </summary>
    public static CursorPage<FeedPostView> Apply(CursorPage<FeedPostView> page, FeedExclusions excluded)
    {
        if (excluded.Posts.Count == 0 && excluded.Blogs.Count == 0 && excluded.Authors.Count == 0)
        {
            return page;
        }

        var posts = excluded.Posts.ToHashSet();
        var blogs = excluded.Blogs.ToHashSet();
        var authors = excluded.Authors.ToHashSet();
        var unavailable = excluded.Unavailable.ToHashSet();
        var coAuthors = excluded.CoAuthors.ToHashSet();
        bool ByBlocked(PostView post) => authors.Contains(post.AuthorAccountId)
            || (post.CoAuthorAccountId is { } coAuthor && coAuthors.Contains(coAuthor));
        return new CursorPage<FeedPostView>(
            [
                .. page.Items
                    .Where(i => !posts.Contains(i.Post.Id)
                        && !blogs.Contains(i.Post.BlogId)
                        && !ByBlocked(i.Post)
                        && (i.Original is not { } original
                            || (!posts.Contains(original.Post.Id)
                                && !blogs.Contains(original.Post.BlogId)
                                && !ByBlocked(original.Post))))
                    .Select(i => i.BestComment?.AuthorAccountId is { } commenter && authors.Contains(commenter)
                        ? i with { BestComment = null }
                        : i)
                    // The cards of embedded posts by blocked authors, and of those blocked by law, become placeholders (ADR-0160).
                    .Select(i => i with
                    {
                        Post = PostEmbeds.ForReader(i.Post, authors, unavailable),
                        Original = i.Original is { } original
                            ? original with { Post = PostEmbeds.ForReader(original.Post, authors, unavailable) }
                            : null,
                    }),
            ],
            page.NextCursor);
    }
}
