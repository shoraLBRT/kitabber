using MassTransit;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>
/// Writes an administrator's mark of authenticity put or taken into the moderators' journal (E16-09, ADR-0259). The line
/// and the inbox record are saved together after it returns (<see cref="BlogVerificationJournalConsumerDefinition"/>),
/// so a repeated event is journaled once.
/// </summary>
public sealed class BlogVerificationJournalConsumer(ModerationDbContext db) : IConsumer<BlogVerificationChanged>
{
    public Task Consume(ConsumeContext<BlogVerificationChanged> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        db.Journal.Add(JournalEntry.OfBlogVerification(context.Message));
        return Task.CompletedTask;
    }
}

/// <summary>The inbox of the Moderation schema for <see cref="BlogVerificationJournalConsumer"/> (ADR-0005).</summary>
public sealed class BlogVerificationJournalConsumerDefinition
    : ModuleConsumerDefinition<BlogVerificationJournalConsumer, ModerationDbContext>;
