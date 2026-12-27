using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Platform.Http.Problems;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// <see cref="IPostDirectory"/> over the schema <c>posts</c> (ADR-0048), without the posts blocked by law, which the
/// Moderation module names (ADR-0191, #563).
/// </summary>
internal sealed class PostDirectory(PostsDbContext db, ILegalBlocks legalBlocks) : IPostDirectory
{
    public async Task<PostSummary?> FindPublishedAsync(Guid postId, CancellationToken cancellationToken)
    {
        var post = await db.Posts.AsNoTracking()
            .Where(p => p.Id == postId && p.Status == PostStatus.Published)
            .Select(p => new
            {
                Summary = new PostSummary(p.Id, p.BlogId, p.AuthorAccountId, p.CommentPolicy),
                p.RepostOfPostId,
            })
            .SingleOrDefaultAsync(cancellationToken);
        return post is null
            || (await legalBlocks.AmongAsync(WithOriginal(postId, post.RepostOfPostId), cancellationToken)).Count > 0
                ? null
                : post.Summary;
    }

    public async Task<PostLegalBlock?> FindLegalBlockAsync(Guid postId, CancellationToken cancellationToken)
    {
        var post = await db.Posts.AsNoTracking()
            .Where(p => p.Id == postId && p.Status == PostStatus.Published)
            .Select(p => new { p.Id, p.RepostOfPostId })
            .SingleOrDefaultAsync(cancellationToken);
        return post is null
            ? null
            : await LegallyBlocked.FindAsync(legalBlocks, post.Id, post.RepostOfPostId, cancellationToken) is { } block
                ? new PostLegalBlock(block.Authority, block.Since)
                : null;
    }

    public async Task<IReadOnlyDictionary<Guid, PostHeadline>> PublishedHeadlinesAsync(
        IReadOnlyCollection<Guid> postIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(postIds);
        var ids = postIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, PostHeadline>();
        }

        var rows = await db.Posts.AsNoTracking()
            .Where(p => ids.Contains(p.Id) && p.Status == PostStatus.Published)
            .Select(p => new { p.Id, p.BlogId, p.Title, p.RepostOfPostId, p.AuthorAccountId })
            .ToListAsync(cancellationToken);
        var blocked = await legalBlocks.AmongAsync(
            [.. rows.SelectMany(p => WithOriginal(p.Id, p.RepostOfPostId)).Distinct()], cancellationToken);
        return rows.Where(p => !WithOriginal(p.Id, p.RepostOfPostId).Any(blocked.Contains))
            .ToDictionary(
                p => p.Id,
                p => new PostHeadline(p.Id, p.BlogId, p.Title, PostSlug.From(p.Title), p.AuthorAccountId));
    }

    public async Task<IReadOnlyList<Guid>> PublishedPostIdsAsync(Guid blogId, CancellationToken cancellationToken)
    {
        var rows = await db.Posts.AsNoTracking()
            .Where(p => p.BlogId == blogId && p.Status == PostStatus.Published)
            .Select(p => new { p.Id, p.RepostOfPostId })
            .ToListAsync(cancellationToken);
        var blocked = await legalBlocks.AmongAsync(
            [.. rows.SelectMany(p => WithOriginal(p.Id, p.RepostOfPostId)).Distinct()], cancellationToken);
        return [.. rows.Where(p => !WithOriginal(p.Id, p.RepostOfPostId).Any(blocked.Contains)).Select(p => p.Id)];
    }

    public async Task<IReadOnlyDictionary<Guid, Guid>> AuthorsAsync(
        IReadOnlyCollection<Guid> postIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(postIds);
        var ids = postIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, Guid>();
        }

        return await db.Posts.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.AuthorAccountId, cancellationToken);
    }

    public async Task<Guid?> FindTelegramPostAsync(string channel, string message, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return await db.Posts.AsNoTracking()
            .Where(p => p.Origin == PostOrigin.Telegram && p.SourceChannel == channel && p.SourceMessage == message)
            .Select(p => (Guid?)p.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    // A repost carries its original, so a block of either keeps it out.
    private static Guid[] WithOriginal(Guid post, Guid? original) => original is { } of ? [post, of] : [post];
}

/// <summary>The legal blocks (ADR-0191) as the addresses of the Posts module answer for them.</summary>
internal static class LegallyBlocked
{
    /// <summary>The block on <paramref name="post"/> or on the original it reposts; <c>null</c> without one.</summary>
    public static async Task<LegalBlockNotice?> FindAsync(
        ILegalBlocks legalBlocks, Guid post, Guid? original, CancellationToken ct) =>
        await legalBlocks.FindAsync(post, ct)
            ?? (original is { } of ? await legalBlocks.FindAsync(of, ct) : null);

    /// <summary>The 451 of the post with who asked; <c>null</c> when no block holds on it or on its original.</summary>
    public static async Task<IResult?> ProblemAsync(
        ILegalBlocks legalBlocks, Guid post, Guid? original, CancellationToken ct) =>
        await FindAsync(legalBlocks, post, original, ct) is { } block
            ? ApiProblems.UnavailableForLegalReasons(PostLegalBlock.Code, block.Authority, block.Since)
            : null;
}
