using MassTransit;
using Platform.Messaging;
using Platform.Modules.Achievements.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>
/// Writes an administrator's edit of a rule of the achievements into the moderators' journal (E16-14b, ADR-0260,
/// ADR-0189). The line and the inbox record are saved together after it returns
/// (<see cref="AchievementRuleJournalConsumerDefinition"/>), so a repeated event is journaled once.
/// </summary>
public sealed class AchievementRuleJournalConsumer(ModerationDbContext db) : IConsumer<AchievementRuleEdited>
{
    public Task Consume(ConsumeContext<AchievementRuleEdited> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        db.Journal.Add(JournalEntry.OfAchievementRule(context.Message));
        return Task.CompletedTask;
    }
}

/// <summary>The inbox of the Moderation schema for <see cref="AchievementRuleJournalConsumer"/> (ADR-0005).</summary>
public sealed class AchievementRuleJournalConsumerDefinition
    : ModuleConsumerDefinition<AchievementRuleJournalConsumer, ModerationDbContext>;
