using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Media.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>«Читайте также» under a post (E07-12, ADR-0211).</summary>
/// <param name="Items">
/// From <see cref="RecommendationRules.Min"/> to <see cref="RecommendationRules.Max"/> posts, the closest to the post
/// first, each as the card of an embedded post (ADR-0160); empty when fewer than that are left for the reader.
/// </param>
public sealed record PostRecommendationsView(IReadOnlyList<EmbeddedPostView> Items);

/// <summary>What the rules need to know of a post (E07-12, ADR-0211).</summary>
/// <param name="TopicId">The topic the post is in; <c>null</c> for a post in a personal blog.</param>
public sealed record RecommendationSubject(Guid AuthorAccountId, Guid? TopicId, IReadOnlyCollection<string> Tags);

/// <summary>A post that may be recommended (E07-12, ADR-0211).</summary>
/// <param name="Hotness">The score of the popular feed (ADR-0086); <c>null</c> until it is computed.</param>
public sealed record RecommendationCandidate(
    Guid Id, Guid BlogId, Guid AuthorAccountId, string[] Tags, DateTimeOffset PublishedAt, double? Hotness);

/// <summary>
/// The rules of «Читайте также» (E07-12, ADR-0211): a post is close to another by the points of the same topic, of the
/// common tags and of the same author; equal ones go by hotness, which joins popularity and freshness. The rules must be
/// explainable to a reader, so a change here is a change of ADR-0211 and of the page «Правила рекомендаций».
/// </summary>
public static class RecommendationRules
{
    /// <summary>The fewest posts the block is shown with.</summary>
    public const int Min = 3;

    /// <summary>The most posts of the block.</summary>
    public const int Max = 6;

    public const int TopicPoints = 3;

    public const int TagPoints = 2;

    /// <summary>How many common tags count: a post with a long list of tags does not win by its length.</summary>
    public const int CountedTags = 3;

    public const int AuthorPoints = 1;

    /// <summary>The most posts of one author, so that the block is not a second feed of their blog.</summary>
    public const int MaxOfOneAuthor = 3;

    public static int Points(RecommendationSubject subject, RecommendationCandidate candidate) =>
        (subject.TopicId == candidate.BlogId ? TopicPoints : 0)
        + (Math.Min(subject.Tags.Intersect(candidate.Tags).Count(), CountedTags) * TagPoints)
        + (subject.AuthorAccountId == candidate.AuthorAccountId ? AuthorPoints : 0);

    /// <summary>The ids of the posts to show, the closest first, at most <see cref="Max"/>.</summary>
    public static IReadOnlyList<Guid> Choose(
        RecommendationSubject subject, IEnumerable<RecommendationCandidate> candidates)
    {
        var chosen = new List<Guid>(Max);
        var byAuthor = new Dictionary<Guid, int>();
        foreach (var candidate in candidates
            .DistinctBy(c => c.Id)
            .Select(c => (Post: c, Points: Points(subject, c)))
            .Where(c => c.Points > 0)
            .OrderByDescending(c => c.Points)
            .ThenByDescending(c => c.Post.Hotness ?? double.MinValue)
            .ThenByDescending(c => c.Post.PublishedAt)
            .ThenByDescending(c => c.Post.Id)
            .Select(c => c.Post))
        {
            var taken = byAuthor.GetValueOrDefault(candidate.AuthorAccountId);
            if (taken == MaxOfOneAuthor)
            {
                continue;
            }

            byAuthor[candidate.AuthorAccountId] = taken + 1;
            chosen.Add(candidate.Id);
            if (chosen.Count == Max)
            {
                break;
            }
        }

        return chosen;
    }
}

/// <summary>
/// <c>GET /api/v1/posts/{id}/recommendations</c> (FR-POST, E07-12, ADR-0211): what to read after a published post. Left
/// out are the posts the signed-in reader opened (ADR-0195, whatever «Скрывать просмотренные» says) or wrote, and what
/// every <see cref="IFeedExclusionSource"/> keeps out of the reader's or a guest's feeds. The answer is one reader's, so
/// it is never cached.
/// </summary>
public sealed class PostRecommendationEndpoints : IApiEndpoints
{
    /// <summary>How many of the newest posts of the topic, of the tags and of the author are compared.</summary>
    private const int _poolSize = 100;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/posts").WithTags("Posts")
            .MapGet("/{id:guid}/recommendations", GetAsync)
            .Produces<PostRecommendationsView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPostRecommendations")
            .WithSummary("3 to 6 unread posts close to a published post by topic, tags and author, or none");
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        ClaimsPrincipal user,
        HttpContext http,
        PostsDbContext db,
        IBlogDirectory blogs,
        IMediaLibrary media,
        IEnumerable<IFeedExclusionSource> exclusionSources,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var post = await db.Posts.AsNoTracking()
            .Where(p => p.Id == id && p.Status == PostStatus.Published && p.RepostOfPostId == null)
            .Select(p => new { p.BlogId, p.AuthorAccountId, p.Tags, p.ReplyToPostId })
            .SingleOrDefaultAsync(ct);
        if (post is null)
        {
            return ApiProblems.NotFound(PostEndpoints.PostNotFoundCode);
        }

        var topic = await blogs.FindAsync(post.BlogId, ct) is { Kind: BlogKind.Topic } ? post.BlogId : (Guid?)null;
        var subject = new RecommendationSubject(post.AuthorAccountId, topic, post.Tags);
        var excluded = await ReaderExclusions.ForAsync(user, exclusionSources, ct);
        // The page already shows the post a reply answers and the replies of the post.
        var open = Open(db, excluded, PostEndpoints.AccountOf(user))
            .Where(p => p.Id != id && p.Id != post.ReplyToPostId && (p.ReplyToPostId == null || p.ReplyToPostId != id));

        var candidates = await PoolAsync(open.Where(p => p.AuthorAccountId == post.AuthorAccountId), db, ct);
        if (topic is { } topicId)
        {
            candidates.AddRange(await PoolAsync(open.Where(p => p.BlogId == topicId), db, ct));
        }

        if (post.Tags.Length > 0)
        {
            var tags = post.Tags;
            candidates.AddRange(await PoolAsync(open.Where(p => p.Tags.Any(t => tags.Contains(t))), db, ct));
        }

        var chosen = RecommendationRules.Choose(subject, candidates).ToList();
        if (chosen.Count < RecommendationRules.Min)
        {
            // Too few close posts: the hottest of the rest fill the block up to the fewest.
            chosen.AddRange(await db.Hotness.AsNoTracking()
                .Join(open.Where(p => !chosen.Contains(p.Id)), h => h.PostId, p => p.Id, (h, p) => new { h.Score, p.Id })
                .OrderByDescending(r => r.Score).ThenByDescending(r => r.Id)
                .Take(RecommendationRules.Min - chosen.Count)
                .Select(r => r.Id)
                .ToListAsync(ct));
        }

        if (chosen.Count < RecommendationRules.Min)
        {
            return TypedResults.Ok(new PostRecommendationsView([]));
        }

        var rows = await db.Posts.AsNoTracking().Where(p => chosen.Contains(p.Id)).ToListAsync(ct);
        return TypedResults.Ok(new PostRecommendationsView(
            await PostEmbeds.CardsAsync([.. rows.OrderBy(p => chosen.IndexOf(p.Id))], blogs, media, ct)));
    }

    /// <summary>
    /// The posts that may be recommended to the reader: published, not reposts, not kept out of their feeds, not written
    /// and not opened by them. A guest has no history, so nothing is known as read by them (ADR-0211).
    /// </summary>
    internal static IQueryable<Post> Open(PostsDbContext db, FeedExclusions excluded, Guid? reader)
    {
        var hiddenPosts = excluded.Posts.ToList();
        var hiddenBlogs = excluded.Blogs.ToList();
        var hiddenAuthors = excluded.Authors.ToList();
        // The query filter of PostsDbContext leaves deleted posts out.
        var open = db.Posts.AsNoTracking()
            .Where(p => p.Status == PostStatus.Published && p.PublishedAt != null && p.RepostOfPostId == null)
            .Where(p => !hiddenPosts.Contains(p.Id)
                && !hiddenBlogs.Contains(p.BlogId)
                && !hiddenAuthors.Contains(p.AuthorAccountId));
        return reader is { } account
            ? open.Where(p => p.AuthorAccountId != account
                && !db.ViewedPosts.Any(v => v.AccountId == account && v.PostId == p.Id))
            : open;
    }

    private static Task<List<RecommendationCandidate>> PoolAsync(
        IQueryable<Post> posts, PostsDbContext db, CancellationToken ct) =>
        posts
            .OrderByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id)
            .Take(_poolSize)
            .Select(p => new RecommendationCandidate(
                p.Id,
                p.BlogId,
                p.AuthorAccountId,
                p.Tags,
                p.PublishedAt!.Value,
                db.Hotness.Where(h => h.PostId == p.Id).Select(h => (double?)h.Score).FirstOrDefault()))
            .ToListAsync(ct);
}
