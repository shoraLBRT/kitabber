using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Polls;

/// <summary>
/// Erases the votes of a deleted account (FR-ID-5, ADR-0087, ADR-0146): its ballots go, their choices with them (the
/// key cascades), so the counts no longer hold them. The removal and the inbox record are saved together after it
/// returns (<see cref="PollsAccountDeletedConsumerDefinition"/>); a repeat, or an account that never voted, does
/// nothing. The name carries the module's: the queue is named after the consumer, and another module's consumer of the
/// same event under the same name would share it and take half of the messages.
/// </summary>
public sealed class PollsAccountDeletedConsumer(PollsDbContext db) : IConsumer<AccountDeleted>
{
    public async Task Consume(ConsumeContext<AccountDeleted> context)
    {
        var account = context.Message.AccountId;
        db.Ballots.RemoveRange(await db.Ballots
            .Include(b => b.Choices)
            .Where(b => b.AccountId == account)
            .ToListAsync(context.CancellationToken));
    }
}

/// <summary>The inbox of the Polls schema for <see cref="PollsAccountDeletedConsumer"/> (ADR-0005).</summary>
public sealed class PollsAccountDeletedConsumerDefinition : ModuleConsumerDefinition<PollsAccountDeletedConsumer, PollsDbContext>;
