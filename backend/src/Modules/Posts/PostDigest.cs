using Microsoft.EntityFrameworkCore;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// <see cref="IPostDigest"/> over the schema <c>posts</c> (E12-07, ADR-0213). Left out are the posts the reader opened or
/// wrote, what every <see cref="IFeedExclusionSource"/> keeps out of their feeds, the topics the administration hid, the
/// authors with a hidden or frozen profile (as in the rating of blogs, ADR-0206), reposts, posts without a title and posts
/// under a moderation warning.
/// </summary>
internal sealed class PostDigest(
    PostsDbContext db,
    IEnumerable<IFeedExclusionSource> exclusionSources,
    IBlogRatingRules blogRules,
    IBlogSubscriptions subscriptions) : IPostDigest
{
    /// <summary>The most posts of one author in a digest.</summary>
    public const int MaxOfOneAuthor = 2;

    /// <summary>How many of the best posts are looked through: enough to fill a digest past the authors with many.</summary>
    private const int _poolSize = 100;

    public async Task<IReadOnlyList<DigestPost>> ChooseAsync(
        Guid readerAccountId, DateTimeOffset since, DateTimeOffset until, int limit, CancellationToken cancellationToken)
    {
        var rules = await blogRules.ExclusionsAsync(cancellationToken);
        var excluded = (await ReaderExclusions.ForAsync(readerAccountId, exclusionSources, cancellationToken))
            .Union(new FeedExclusions([], rules.Topics, rules.Owners));
        var open = PostRecommendationEndpoints.Open(db, excluded, readerAccountId)
            .Where(p => p.PublishedAt >= since && p.PublishedAt < until && p.Title != null && p.ModerationWarning == null);

        var subscribed = await subscriptions.SubscribedBlogsAsync(readerAccountId, cancellationToken);
        var blogs = subscribed.Select(b => b.Id).ToList();
        // The posts of a personal blog's owner are the blog's posts, whatever topic they are in (ADR-0085).
        var authors = subscribed.Where(b => b.Kind == BlogKind.Personal && b.OwnerAccountId != null)
            .Select(b => b.OwnerAccountId!.Value).ToList();
        List<DigestPost> pool = blogs.Count == 0
            ? []
            : await BestAsync(open.Where(p => blogs.Contains(p.BlogId) || authors.Contains(p.AuthorAccountId)), cancellationToken);
        pool.AddRange(await BestAsync(open, cancellationToken));
        return [.. pool.DistinctBy(p => p.Id).GroupBy(p => p.AuthorAccountId).SelectMany(g => g.Take(MaxOfOneAuthor))
            .OrderBy(pool.IndexOf).Take(limit)];
    }

    private Task<List<DigestPost>> BestAsync(IQueryable<Post> posts, CancellationToken ct) =>
        posts
            .OrderByDescending(p => db.Hotness.Where(h => h.PostId == p.Id).Select(h => (int?)h.Rating).FirstOrDefault() ?? 0)
            .ThenByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id)
            .Take(_poolSize)
            .Select(p => new DigestPost(p.Id, p.Title!, p.BlogId, p.AuthorAccountId))
            .ToListAsync(ct);
}
