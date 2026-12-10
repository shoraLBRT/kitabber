using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Comments;

/// <summary>
/// Erases the guest comments of an unlinked channel whatever its author chose for the posts (FR-TG-1, E19-18, ADR-0256):
/// the platform no longer needs the words of people who never came to it (ADR-0003, question 6). Each guest comment of
/// the channel's posts is erased (<see cref="Comment.EraseGuest"/>): its text, name and links go, the mark with the
/// number of the message stays, so the bridge does not carry it over again. The threads of the channel keep only numbers
/// and stay. The changes and the inbox record are saved together after it returns
/// (<see cref="ChannelUnlinkedCommentsConsumerDefinition"/>); a repeat finds nothing left to erase.
/// </summary>
public sealed class ChannelUnlinkedCommentsConsumer(CommentsDbContext db, TimeProvider time) : IConsumer<ChannelUnlinked>
{
    public async Task Consume(ConsumeContext<ChannelUnlinked> context)
    {
        var channel = context.Message.Channel;
        var ct = context.CancellationToken;
        var posts = db.GuestThreads.Where(t => t.Channel == channel && t.PostId != null).Select(t => t.PostId!.Value);
        var comments = await db.Comments.IgnoreQueryFilters()
            .Where(c => c.Kind == CommentKind.Guest
                && posts.Contains(c.PostId)
                && (c.DeletedAt == null || c.GuestName != string.Empty))
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        foreach (var comment in comments)
        {
            comment.EraseGuest(now);
        }
    }
}

/// <summary>The inbox of the Comments schema for <see cref="ChannelUnlinkedCommentsConsumer"/> (ADR-0005).</summary>
public sealed class ChannelUnlinkedCommentsConsumerDefinition
    : ModuleConsumerDefinition<ChannelUnlinkedCommentsConsumer, CommentsDbContext>;
