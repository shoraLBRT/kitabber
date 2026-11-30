using MassTransit;
using Platform.Messaging;
using Platform.Modules.Comments.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>
/// Writes a thread of comments the post's author deleted into the moderators' journal (E09-13, ADR-0184). The line and
/// the inbox record are saved together after it returns (<see cref="CommentThreadJournalConsumerDefinition"/>), so a
/// repeated event is journaled once.
/// </summary>
public sealed class CommentThreadJournalConsumer(ModerationDbContext db) : IConsumer<CommentThreadDeleted>
{
    public Task Consume(ConsumeContext<CommentThreadDeleted> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        db.Journal.Add(JournalEntry.OfCommentThread(context.Message));
        return Task.CompletedTask;
    }
}

/// <summary>The inbox of the Moderation schema for <see cref="CommentThreadJournalConsumer"/> (ADR-0005).</summary>
public sealed class CommentThreadJournalConsumerDefinition
    : ModuleConsumerDefinition<CommentThreadJournalConsumer, ModerationDbContext>;
