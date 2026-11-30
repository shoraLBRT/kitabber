using MassTransit;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>
/// Writes an administrator's action on a topic into the moderators' journal (E15-12, ADR-0176). The line and the inbox
/// record are saved together after it returns (<see cref="TopicJournalConsumerDefinition"/>), so a repeated event is
/// journaled once.
/// </summary>
public sealed class TopicJournalConsumer(ModerationDbContext db) : IConsumer<TopicAdministered>
{
    public Task Consume(ConsumeContext<TopicAdministered> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        db.Journal.Add(JournalEntry.OfTopic(context.Message));
        return Task.CompletedTask;
    }
}

/// <summary>The inbox of the Moderation schema for <see cref="TopicJournalConsumer"/> (ADR-0005).</summary>
public sealed class TopicJournalConsumerDefinition : ModuleConsumerDefinition<TopicJournalConsumer, ModerationDbContext>;
