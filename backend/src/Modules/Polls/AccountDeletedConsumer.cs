using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Polls;

/// <summary>
/// Erases the votes of a deleted account (FR-ID-5, ADR-0087, ADR-0146): its ballots go, their choices with them (the
/// key cascades), so the counts no longer hold them. The removal and the inbox record are saved together after it
/// returns (<see cref="AccountDeletedConsumerDefinition"/>); a repeat, or an account that never voted, does nothing.
/// </summary>
public sealed class AccountDeletedConsumer(PollsDbContext db) : IConsumer<AccountDeleted>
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

/// <summary>The inbox of the Polls schema for <see cref="AccountDeletedConsumer"/> (ADR-0005).</summary>
public sealed class AccountDeletedConsumerDefinition : ModuleConsumerDefinition<AccountDeletedConsumer, PollsDbContext>;
