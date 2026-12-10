using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Posts.Telegram;

/// <summary>
/// Takes off the posts carried over from an unlinked channel when its author chose to hide them (FR-TG-1, E19-18,
/// ADR-0256): each published post of the author from that channel becomes their draft (<see cref="Post.Unpublish"/>),
/// with its address and the date of its first publication kept, and leaves search (<see cref="PostChanged"/>). The
/// author may publish any of them again. With the posts kept nothing changes here. The changes and the inbox record are
/// saved together after it returns (<see cref="ChannelUnlinkedPostsConsumerDefinition"/>); a repeat finds nothing left
/// to take off.
/// </summary>
public sealed class ChannelUnlinkedPostsConsumer(PostsDbContext db, FeedPageCache feed, TimeProvider time)
    : IConsumer<ChannelUnlinked>
{
    public async Task Consume(ConsumeContext<ChannelUnlinked> context)
    {
        var unlinked = context.Message;
        if (!unlinked.HidePosts)
        {
            return;
        }

        var ct = context.CancellationToken;
        var posts = await db.Posts
            .Where(p => p.SourceChannel == unlinked.Channel
                && p.AuthorAccountId == unlinked.OwnerAccountId
                && p.Status == PostStatus.Published
                && p.RepostOfPostId == null)
            .ToListAsync(ct);
        if (posts.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        foreach (var post in posts)
        {
            post.Unpublish(now);
            await context.Publish(new PostChanged(post.Id, now), ct);
        }

        await feed.InvalidateAsync(ct);
    }
}

/// <summary>The inbox of the Posts schema for <see cref="ChannelUnlinkedPostsConsumer"/> (ADR-0005).</summary>
public sealed class ChannelUnlinkedPostsConsumerDefinition
    : ModuleConsumerDefinition<ChannelUnlinkedPostsConsumer, PostsDbContext>;
