using MassTransit;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>
/// Writes an administrator's edit of the stop list of topic names into the moderators' journal (E15-12b, ADR-0176). The
/// line and the inbox record are saved together after it returns (<see cref="TopicStopWordJournalConsumerDefinition"/>),
/// so a repeated event is journaled once.
/// </summary>
public sealed class TopicStopWordJournalConsumer(ModerationDbContext db) : IConsumer<TopicStopWordEdited>
{
    public Task Consume(ConsumeContext<TopicStopWordEdited> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        db.Journal.Add(JournalEntry.OfTopicStopWord(context.Message));
        return Task.CompletedTask;
    }
}

/// <summary>The inbox of the Moderation schema for <see cref="TopicStopWordJournalConsumer"/> (ADR-0005).</summary>
public sealed class TopicStopWordJournalConsumerDefinition : ModuleConsumerDefinition<TopicStopWordJournalConsumer, ModerationDbContext>;
