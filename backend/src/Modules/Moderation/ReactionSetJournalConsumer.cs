using MassTransit;
using Platform.Messaging;
using Platform.Modules.Reactions.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>
/// Writes an administrator's edit of the directory of reactions into the moderators' journal (E15-13, ADR-0189). The
/// line and the inbox record are saved together after it returns (<see cref="ReactionSetJournalConsumerDefinition"/>),
/// so a repeated event is journaled once.
/// </summary>
public sealed class ReactionSetJournalConsumer(ModerationDbContext db) : IConsumer<ReactionSetEdited>
{
    public Task Consume(ConsumeContext<ReactionSetEdited> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        db.Journal.Add(JournalEntry.OfReactionSet(context.Message));
        return Task.CompletedTask;
    }
}

/// <summary>The inbox of the Moderation schema for <see cref="ReactionSetJournalConsumer"/> (ADR-0005).</summary>
public sealed class ReactionSetJournalConsumerDefinition : ModuleConsumerDefinition<ReactionSetJournalConsumer, ModerationDbContext>;
