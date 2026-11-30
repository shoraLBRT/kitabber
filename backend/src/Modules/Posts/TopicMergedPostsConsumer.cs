using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts;

/// <summary>
/// Moves the posts of a merged topic into the topic that took it (E15-12, ADR-0176), deleted and draft ones too, so the
/// author finds every post where the topic now is. Each moved post is announced with <see cref="PostChanged"/> (search
/// follows, ADR-0094) and the cached feed pages are dropped. The moves and the inbox record are saved together after it
/// returns (<see cref="TopicMergedPostsConsumerDefinition"/>); a repeat finds nothing left to move. Other actions on
/// topics change no post.
/// </summary>
public sealed class TopicMergedPostsConsumer(PostsDbContext db, FeedPageCache feed, TimeProvider time)
    : IConsumer<TopicAdministered>
{
    public async Task Consume(ConsumeContext<TopicAdministered> context)
    {
        if (context.Message is not { Action: TopicAdminActions.Merge, IntoTopicId: { } into } merged)
        {
            return;
        }

        var from = merged.TopicId;
        var now = time.GetUtcNow();
        var posts = await db.Posts.IgnoreQueryFilters()
            .Where(p => p.BlogId == from || p.BarredBlogId == from)
            .ToListAsync(context.CancellationToken);
        foreach (var post in posts.Where(p => p.MoveOnTopicMerge(from, into, now)))
        {
            await context.Publish(new PostChanged(post.Id, now), context.CancellationToken);
        }

        if (posts.Count > 0)
        {
            await feed.InvalidateAsync(context.CancellationToken);
        }
    }
}

/// <summary>The inbox of the Posts schema for <see cref="TopicMergedPostsConsumer"/> (ADR-0005).</summary>
public sealed class TopicMergedPostsConsumerDefinition
    : ModuleConsumerDefinition<TopicMergedPostsConsumer, PostsDbContext>;
