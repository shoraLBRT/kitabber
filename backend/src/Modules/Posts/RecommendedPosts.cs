using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>A row of the recommended posts (E14-06, ADR-0221).</summary>
/// <param name="Post">The card of an embedded post (ADR-0160); <c>post.blog</c> is what «Подписаться» follows.</param>
/// <param name="Subscribed">Whether the reader follows the blog or topic the post is in; <c>false</c> for a guest.</param>
public sealed record RecommendedPostView(EmbeddedPostView Post, bool Subscribed);

/// <summary>The recommended posts of the section «Рейтинг» (E14-06, FR-SEARCH, ADR-0221).</summary>
/// <param name="Items">At most <see cref="RecommendedPostRules.Max"/> posts, the best match first.</param>
/// <param name="Personal">
/// Whether the reader's subscriptions or history chose any of the posts; <c>false</c> when all of them are just popular, as
/// for a guest or a new account.
/// </param>
public sealed record RecommendedPostsView(IReadOnlyList<RecommendedPostView> Items, bool Personal);

/// <summary>What a reader follows and what the posts they opened have in common (E14-06, ADR-0221).</summary>
public sealed record ReaderInterests(
    IReadOnlySet<Guid> FollowedTopics,
    IReadOnlySet<Guid> FollowedAuthors,
    IReadOnlySet<Guid> ReadTopics,
    IReadOnlySet<Guid> ReadAuthors,
    IReadOnlySet<string> ReadTags);

/// <summary>
/// The rules of the recommended posts (E14-06, ADR-0221): points for the reader's subscriptions and for what the posts they
/// opened have in common; equal posts go by hotness, so a reader nothing is known about gets the popular ones. The rules are
/// published: a change here is a change of ADR-0221 and of the text of the page «Правила рекомендаций» (StaticPageCatalog).
/// </summary>
public static class RecommendedPostRules
{
    /// <summary>The most posts of the list; it has no next page.</summary>
    public const int Max = 20;

    /// <summary>How many of the posts opened last are looked at.</summary>
    public const int OpenedPosts = 50;

    /// <summary>In how many of the opened posts a topic, an author or a tag has to repeat: one opening says nothing.</summary>
    public const int Repeats = 2;

    /// <summary>The points of a followed topic, and of a followed author wherever they write.</summary>
    public const int FollowedPoints = 3;

    /// <summary>The points of a topic, and of an author, that repeat in the opened posts.</summary>
    public const int ReadPoints = 2;

    /// <summary>The points of each tag that repeats in the opened posts.</summary>
    public const int TagPoints = 1;

    /// <summary>How many such tags of a post count.</summary>
    public const int CountedTags = 3;

    /// <summary>The most posts of one author.</summary>
    public const int MaxOfOneAuthor = 3;

    /// <summary>The most posts of one topic.</summary>
    public const int MaxOfOneTopic = 5;

    /// <summary>A post older than these days gets no points: it comes only as a popular one.</summary>
    public const int FreshDays = 30;

    /// <summary>The interests of a reader who follows <paramref name="followed"/> and opened <paramref name="opened"/>.</summary>
    public static ReaderInterests Interests(
        IReadOnlyCollection<BlogSummary> followed, IReadOnlyCollection<RecommendationSubject> opened) =>
        new(
            followed.Where(b => b.Kind == BlogKind.Topic).Select(b => b.Id).ToHashSet(),
            followed.Where(b => b.Kind == BlogKind.Personal).Select(b => b.OwnerAccountId).OfType<Guid>().ToHashSet(),
            Repeated(opened.Select(p => p.TopicId).OfType<Guid>()),
            Repeated(opened.Select(p => p.AuthorAccountId)),
            Repeated(opened.SelectMany(p => p.Tags.Distinct())));

    /// <summary>The earliest publication time that still gets points at <paramref name="now"/>.</summary>
    public static DateTimeOffset FreshSince(DateTimeOffset now) => now.AddDays(-FreshDays);

    public static int Points(ReaderInterests interests, RecommendationCandidate candidate, DateTimeOffset now) =>
        candidate.PublishedAt < FreshSince(now)
            ? 0
            : (interests.FollowedTopics.Contains(candidate.BlogId) ? FollowedPoints : 0)
                + (interests.FollowedAuthors.Contains(candidate.AuthorAccountId) ? FollowedPoints : 0)
                + (interests.ReadTopics.Contains(candidate.BlogId) ? ReadPoints : 0)
                + (interests.ReadAuthors.Contains(candidate.AuthorAccountId) ? ReadPoints : 0)
                + (Math.Min(candidate.Tags.Distinct().Count(interests.ReadTags.Contains), CountedTags) * TagPoints);

    /// <summary>
    /// The posts to show, the best match first and the popular ones after them, at most <see cref="Max"/>.
    /// <c>Personal</c> tells whether any of them has a point.
    /// </summary>
    public static (IReadOnlyList<Guid> Posts, bool Personal) Choose(
        ReaderInterests interests, IEnumerable<RecommendationCandidate> candidates, DateTimeOffset now)
    {
        // A personal blog has one author, whose limit is the lower one, so the limit of a blog is that of a topic.
        var chosen = RecommendationRules.Pick(
            candidates, c => Points(interests, c, now), Max, MaxOfOneAuthor, MaxOfOneTopic);
        return ([.. chosen.Select(c => c.Id)], chosen.Any(c => Points(interests, c, now) > 0));
    }

    private static HashSet<T> Repeated<T>(IEnumerable<T> values) =>
        values.GroupBy(v => v).Where(g => g.Count() >= Repeats).Select(g => g.Key).ToHashSet();
}

/// <summary>
/// <c>GET /api/v1/recommendations</c> (E14-06, FR-SEARCH, ADR-0221): the recommended posts of the section «Рейтинг», by the
/// reader's subscriptions and the posts they opened (ADR-0195), popular ones for a guest. Left out is what «Читайте также»
/// leaves out (<see cref="PostRecommendationEndpoints.Open"/>). The answer is one reader's, so it is never cached.
/// </summary>
public sealed class RecommendedPostEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGet("/recommendations", GetAsync)
            .WithTags("Posts")
            .Produces<RecommendedPostsView>()
            .WithName("GetRecommendedPosts")
            .WithSummary("Up to 20 unread posts by the reader's subscriptions and history, popular ones for a guest");
    }

    private static async Task<IResult> GetAsync(
        ClaimsPrincipal user,
        HttpContext http,
        PostsDbContext db,
        IBlogDirectory blogs,
        IBlogSubscriptions subscriptions,
        IMediaLibrary media,
        IEnumerable<IFeedExclusionSource> exclusionSources,
        TimeProvider time,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var reader = PostEndpoints.AccountOf(user);
        var now = time.GetUtcNow();
        var excluded = await ReaderExclusions.ForAsync(user, exclusionSources, ct);

        // Nothing is kept about a guest, so they have no interests and every post is one of the popular.
        IReadOnlyList<BlogSummary> followed = reader is { } follower
            ? await subscriptions.SubscribedBlogsAsync(follower, ct)
            : [];
        var opened = reader is { } account ? await OpenedAsync(account, excluded, db, blogs, ct) : [];
        var interests = RecommendedPostRules.Interests(followed, opened);

        var open = PostRecommendationEndpoints.Open(db, excluded, reader);
        var candidates = await PostRecommendationEndpoints.HottestAsync(
            open, db, PostRecommendationEndpoints.PoolSize, ct);
        var since = RecommendedPostRules.FreshSince(now);
        foreach (var pool in Pools(open.Where(p => p.PublishedAt >= since), interests))
        {
            candidates.AddRange(await PostRecommendationEndpoints.PoolAsync(pool, db, ct));
        }

        var (posts, personal) = RecommendedPostRules.Choose(interests, candidates, now);
        var chosen = posts.ToList();
        var rows = await db.Posts.AsNoTracking().Where(p => chosen.Contains(p.Id)).ToListAsync(ct);
        var cards = await PostEmbeds.CardsAsync([.. rows.OrderBy(p => chosen.IndexOf(p.Id))], blogs, media, ct);
        var subscribed = followed.Select(b => b.Id).ToHashSet();
        return TypedResults.Ok(new RecommendedPostsView(
            [.. cards.Select(c => new RecommendedPostView(c, c.Blog is { } blog && subscribed.Contains(blog.Id)))],
            personal));
    }

    /// <summary>The fresh posts that may have a point: of the subscriptions, of the topics and authors read, of the tags.</summary>
    private static IEnumerable<IQueryable<Post>> Pools(IQueryable<Post> fresh, ReaderInterests interests)
    {
        var followedTopics = interests.FollowedTopics.ToList();
        var followedAuthors = interests.FollowedAuthors.ToList();
        if (followedTopics.Count + followedAuthors.Count > 0)
        {
            yield return fresh.Where(p => followedTopics.Contains(p.BlogId) || followedAuthors.Contains(p.AuthorAccountId));
        }

        var readTopics = interests.ReadTopics.ToList();
        var readAuthors = interests.ReadAuthors.ToList();
        if (readTopics.Count + readAuthors.Count > 0)
        {
            yield return fresh.Where(p => readTopics.Contains(p.BlogId) || readAuthors.Contains(p.AuthorAccountId));
        }

        var tags = interests.ReadTags.ToList();
        if (tags.Count > 0)
        {
            yield return fresh.Where(p => p.Tags.Any(t => tags.Contains(t)));
        }
    }

    /// <summary>
    /// The posts of other people the reader opened last. What they hid or blocked since says nothing of their interests.
    /// </summary>
    private static async Task<IReadOnlyCollection<RecommendationSubject>> OpenedAsync(
        Guid reader, FeedExclusions excluded, PostsDbContext db, IBlogDirectory blogs, CancellationToken ct)
    {
        var opened = await db.ViewedPosts.AsNoTracking()
            .Where(v => v.AccountId == reader)
            .Join(
                PostRecommendationEndpoints.Shown(db, excluded).Where(p => p.AuthorAccountId != reader),
                v => v.PostId,
                p => p.Id,
                (v, p) => new { v.ViewedAt, p.Id, p.BlogId, p.AuthorAccountId, p.Tags })
            .OrderByDescending(r => r.ViewedAt).ThenByDescending(r => r.Id)
            .Take(RecommendedPostRules.OpenedPosts)
            .ToListAsync(ct);
        if (opened.Count == 0)
        {
            return [];
        }

        var topics = (await blogs.CardsAsync([.. opened.Select(p => p.BlogId).Distinct()], [], ct))
            .Where(b => b.Kind == BlogKind.Topic)
            .Select(b => b.Id)
            .ToHashSet();
        return
        [
            .. opened.Select(p => new RecommendationSubject(
                p.AuthorAccountId, topics.Contains(p.BlogId) ? p.BlogId : null, p.Tags)),
        ];
    }
}
