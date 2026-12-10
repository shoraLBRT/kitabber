using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// Erases the posts of a deleted account (FR-ID-5, E03-11, ADR-0180) as its owner chose: with
/// <see cref="AccountContentFates.Delete"/> every post is purged (<see cref="Post.Purge"/>) with its versions; with
/// <see cref="AccountContentFates.Anonymize"/> the published posts stay without the author's profile (the Blogs module
/// erases it), and only what nobody read — drafts never published and deleted posts — is purged. Each purged post is
/// announced with <see cref="PostChanged"/> (search follows) and the cached feed pages are dropped. The changes and the
/// inbox record are saved together after it returns (<see cref="PostsAccountDeletedConsumerDefinition"/>); a repeat
/// purges the same posts again without harm.
/// </summary>
public sealed class PostsAccountDeletedConsumer(PostsDbContext db, FeedPageCache feed, TimeProvider time)
    : IConsumer<AccountDeleted>
{
    public async Task Consume(ConsumeContext<AccountDeleted> context)
    {
        var account = context.Message.AccountId;
        var ct = context.CancellationToken;
        var deleteAll = context.Message.Content == AccountContentFates.Delete;
        // The history of opened posts is the person's own (E08-10, ADR-0195): it goes whatever becomes of the posts.
        await db.ViewedPosts.Where(v => v.AccountId == account).ExecuteDeleteAsync(ct);
        // The imports of the account's channels and their reports stop and go (ADR-0241); their items go with them.
        await db.TelegramImports.Where(i => i.AccountId == account).ExecuteDeleteAsync(ct);
        // So do the new posts of its channels on their way (ADR-0242).
        await db.TelegramRelays.Where(r => r.AccountId == account).ExecuteDeleteAsync(ct);
        await db.TelegramPostSyncs.Where(s => s.AccountId == account).ExecuteDeleteAsync(ct);
        // A co-authorship ends with the account, whatever becomes of its own posts: the post is its author's (ADR-0232).
        await db.CoAuthorInvitations
            .Where(i => i.AccountId == account
                || db.Posts.IgnoreQueryFilters().Any(p => p.Id == i.PostId && p.AuthorAccountId == account))
            .ExecuteDeleteAsync(ct);
        var left = await db.Posts.IgnoreQueryFilters()
            .Where(p => p.CoAuthorAccountId == account)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.CoAuthorAccountId, (Guid?)null), ct);
        var posts = await db.Posts.IgnoreQueryFilters()
            .Where(p => p.AuthorAccountId == account && (deleteAll || p.PublishedAt == null || p.DeletedAt != null))
            .ToListAsync(ct);
        if (posts.Count == 0)
        {
            if (left > 0)
            {
                await feed.InvalidateAsync(ct);
            }

            return;
        }

        var now = time.GetUtcNow();
        var ids = posts.Select(p => p.Id).ToList();
        db.PostVersions.RemoveRange(await db.PostVersions.Where(v => ids.Contains(v.PostId)).ToListAsync(ct));
        foreach (var post in posts)
        {
            post.Purge(now);
            await context.Publish(new PostChanged(post.Id, now), ct);
        }

        await feed.InvalidateAsync(ct);
    }
}

/// <summary>The inbox of the Posts schema for <see cref="PostsAccountDeletedConsumer"/> (ADR-0005).</summary>
public sealed class PostsAccountDeletedConsumerDefinition
    : ModuleConsumerDefinition<PostsAccountDeletedConsumer, PostsDbContext>;
