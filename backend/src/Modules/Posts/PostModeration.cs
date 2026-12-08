using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// <see cref="IPostModeration"/> over the schema <c>posts</c> (E15-04, ADR-0169). Each change is saved with the same
/// <see cref="PostChanged"/> event as the author's own action (search follows, ADR-0094) and drops the cached feed pages
/// (ADR-0080). Taking off and publishing again announce nothing new: the post was announced at its first publication.
/// </summary>
internal sealed class PostModeration(
    PostsDbContext db, IModuleOutbox<PostsDbContext> outbox, FeedPageCache feed, TimeProvider time) : IPostModeration
{
    public async Task<ModeratedPost?> FindAsync(Guid postId, CancellationToken cancellationToken) =>
        await db.Posts.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == postId)
            .Select(p => new ModeratedPost(
                p.Id,
                p.BlogId,
                p.AuthorAccountId,
                p.Status == PostStatus.Published,
                p.DeletedAt != null,
                p.RepostOfPostId != null,
                p.PinnedAt != null,
                p.EditorialAt != null,
                p.HomePinnedAt != null,
                p.ModerationWarning))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<bool> HoldAsync(Guid postId, CancellationToken cancellationToken)
    {
        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null || post.IsRepost || post.Status != PostStatus.Published)
        {
            return false;
        }

        post.Hold(time.GetUtcNow());
        return await SaveAsync(post, cancellationToken);
    }

    public async Task<bool> ReleaseAsync(Guid postId, CancellationToken cancellationToken)
    {
        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null || !post.IsHeldByModeration)
        {
            return false;
        }

        post.Release();
        if (post.IsUnpublished)
        {
            // Published again as it was taken off (ADR-0155): a version of what readers see, announced to no one.
            post.Publish(time.GetUtcNow());
            await PostVersions.RecordAsync(db, post, PostVersionKind.Republished, post.UpdatedAt, ct: cancellationToken);
        }

        return await SaveAsync(post, cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid postId, CancellationToken cancellationToken)
    {
        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null)
        {
            return false;
        }

        post.Delete(time.GetUtcNow());
        return await SaveAsync(post, cancellationToken);
    }

    public async Task<bool> RestoreAsync(Guid postId, CancellationToken cancellationToken)
    {
        var post = await db.Posts.IgnoreQueryFilters().SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null || !post.IsDeleted)
        {
            return false;
        }

        post.Restore();
        return await SaveAsync(post, cancellationToken);
    }

    public async Task<bool> MoveAsync(Guid postId, Guid blogId, Guid? barredBlogId, CancellationToken cancellationToken)
    {
        var post = await db.Posts.IgnoreQueryFilters().SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null)
        {
            return false;
        }

        post.MoveByModeration(blogId, barredBlogId, time.GetUtcNow());
        return await SaveAsync(post, cancellationToken);
    }

    public async Task<bool> PinAsync(Guid postId, bool pinned, CancellationToken cancellationToken)
    {
        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null || (pinned && post.Status != PostStatus.Published))
        {
            return false;
        }

        if (pinned && post.PinnedAt is null)
        {
            // One pinned post per blog (ADR-0126): the previous one loses its pin in the same change.
            var previous = await db.Posts
                .Where(p => p.BlogId == post.BlogId && p.Id != post.Id && p.PinnedAt != null)
                .ToListAsync(cancellationToken);
            previous.ForEach(p => p.Unpin());
            post.Pin(time.GetUtcNow());
        }
        else if (!pinned)
        {
            post.Unpin();
        }

        // Search does not follow a pin: only the blog's feed shows it, so only the cached pages go.
        await db.SaveChangesAsync(cancellationToken);
        await feed.InvalidateAsync(cancellationToken);
        return true;
    }

    public async Task<bool> MarkEditorialAsync(Guid postId, bool editorial, CancellationToken cancellationToken)
    {
        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null || (editorial && post.IsRepost))
        {
            return false;
        }

        post.MarkEditorial(editorial, time.GetUtcNow());
        // The mark is on the post's card in every feed and, later, in search: the same event as any change of the post.
        return await SaveAsync(post, cancellationToken);
    }

    public async Task<bool> WarnAsync(Guid postId, string? warning, CancellationToken cancellationToken)
    {
        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null || (warning is not null && post.IsRepost))
        {
            return false;
        }

        post.Warn(warning, time.GetUtcNow());
        // The warning is on the post's card in every feed: the same event as any change of the post.
        return await SaveAsync(post, cancellationToken);
    }

    public async Task<bool> PinOnHomeAsync(Guid postId, bool pinned, CancellationToken cancellationToken)
    {
        var post = await db.Posts.SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null || (pinned && (post.Status != PostStatus.Published || post.IsRepost)))
        {
            return false;
        }

        if (pinned && post.HomePinnedAt is null)
        {
            // One post pinned on the main feeds (ADR-0194): the previous one loses its pin in the same change.
            var previous = await db.Posts
                .Where(p => p.Id != post.Id && p.HomePinnedAt != null)
                .ToListAsync(cancellationToken);
            previous.ForEach(p => p.UnpinFromHome());
            post.PinOnHome(time.GetUtcNow());
        }
        else if (!pinned)
        {
            post.UnpinFromHome();
        }

        // Search does not follow a pin: only the main feeds show it, so only the cached pages go.
        await db.SaveChangesAsync(cancellationToken);
        await feed.InvalidateAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<EditorialPost>> EditorialAsync(int limit, CancellationToken cancellationToken)
    {
        var rows = await db.Posts.AsNoTracking()
            .Where(p => p.EditorialAt != null || p.HomePinnedAt != null)
            .OrderBy(p => p.HomePinnedAt == null).ThenByDescending(p => p.EditorialAt)
            .Take(limit + 1)
            .Select(p => new EditorialPost(
                p.Id,
                p.BlogId,
                p.AuthorAccountId,
                p.Title,
                p.Status == PostStatus.Published,
                p.EditorialAt,
                p.HomePinnedAt))
            .ToListAsync(cancellationToken);
        // The pinned post comes first and is not counted against the marked ones.
        return rows.Count > limit && rows[0].HomePinnedAt is not null ? rows : [.. rows.Take(limit)];
    }

    public async Task<IReadOnlyList<WarnedPost>> WarnedAsync(int limit, CancellationToken cancellationToken) =>
        await db.Posts.AsNoTracking()
            .Where(p => p.ModerationWarnedAt != null)
            .OrderByDescending(p => p.ModerationWarnedAt)
            .Take(limit)
            .Select(p => new WarnedPost(
                p.Id,
                p.BlogId,
                p.AuthorAccountId,
                p.Title,
                p.Status == PostStatus.Published,
                p.ModerationWarning!,
                p.ModerationWarnedAt!.Value))
            .ToListAsync(cancellationToken);

    public async Task<bool> PurgeAsync(Guid postId, CancellationToken cancellationToken)
    {
        var post = await db.Posts.IgnoreQueryFilters().SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null)
        {
            return false;
        }

        post.Purge(time.GetUtcNow());
        // What the author wrote goes with every version of it.
        db.PostVersions.RemoveRange(await db.PostVersions.Where(v => v.PostId == postId).ToListAsync(cancellationToken));
        return await SaveAsync(post, cancellationToken);
    }

    public Task RefreshFeedsAsync(CancellationToken cancellationToken) => feed.InvalidateAsync(cancellationToken);

    private async Task<bool> SaveAsync(Post post, CancellationToken ct)
    {
        await outbox.Publish(new PostChanged(post.Id, time.GetUtcNow()), ct);
        await db.SaveChangesAsync(ct);
        await feed.InvalidateAsync(ct);
        return true;
    }
}
