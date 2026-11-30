using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Blogs.Topics;

/// <summary>
/// Erases what the Blogs module keeps of a deleted account (FR-ID-5, ADR-0087, ADR-0121, ADR-0180): its appointments as a
/// topic moderator, the transfer offers it made or received, its subscriptions and the subscriptions to its personal
/// blog, the nicknames that blog gave up, and the blog's profile (<see cref="Subsite.Erase"/>; the row stays for the
/// posts kept without an author). Search forgets the blog by <see cref="BlogChanged"/>. The changes and the inbox record
/// are saved together after it returns (<see cref="AccountDeletedBlogsConsumerDefinition"/>); a repeat finds nothing
/// left to erase.
/// </summary>
public sealed class AccountDeletedBlogsConsumer(BlogsDbContext db) : IConsumer<AccountDeleted>
{
    public async Task Consume(ConsumeContext<AccountDeleted> context)
    {
        var account = context.Message.AccountId;
        var ct = context.CancellationToken;
        db.TopicModerators.RemoveRange(await db.TopicModerators
            .Where(m => m.AccountId == account)
            .ToListAsync(ct));
        db.TopicTransferOffers.RemoveRange(await db.TopicTransferOffers
            .Where(o => o.FromAccountId == account || o.ToAccountId == account)
            .ToListAsync(ct));

        var blog = await db.Subsites
            .SingleOrDefaultAsync(s => s.Type == SubsiteType.Personal && s.OwnerAccountId == account, ct);
        db.Subscriptions.RemoveRange(await db.Subscriptions
            .Where(s => s.AccountId == account || (blog != null && s.SubsiteId == blog.Id))
            .ToListAsync(ct));
        if (blog is null)
        {
            return;
        }

        db.FormerNicknames.RemoveRange(await db.FormerNicknames.Where(f => f.SubsiteId == blog.Id).ToListAsync(ct));
        if (blog.ErasedAt is null)
        {
            blog.Erase(context.Message.OccurredAt);
            await context.Publish(new BlogChanged(blog.Id, context.Message.OccurredAt), ct);
        }
    }
}

/// <summary>The inbox of the Blogs schema for <see cref="AccountDeletedBlogsConsumer"/> (ADR-0005).</summary>
public sealed class AccountDeletedBlogsConsumerDefinition
    : ModuleConsumerDefinition<AccountDeletedBlogsConsumer, BlogsDbContext>;

/// <summary>
/// Hides the personal blog of a frozen account, or of one waiting for its erasure (E03-11, ADR-0180); search forgets it
/// until <see cref="AccountUnfrozenBlogsConsumer"/>. A repeat keeps the first time.
/// </summary>
public sealed class AccountFrozenBlogsConsumer(BlogsDbContext db) : IConsumer<AccountFrozen>
{
    public async Task Consume(ConsumeContext<AccountFrozen> context)
    {
        var account = context.Message.AccountId;
        if (await db.Subsites.SingleOrDefaultAsync(
                s => s.Type == SubsiteType.Personal && s.OwnerAccountId == account, context.CancellationToken)
            is { ErasedAt: null } blog)
        {
            blog.Freeze(context.Message.OccurredAt);
            await context.Publish(new BlogChanged(blog.Id, context.Message.OccurredAt), context.CancellationToken);
        }
    }
}

/// <summary>The inbox of the Blogs schema for <see cref="AccountFrozenBlogsConsumer"/> (ADR-0005).</summary>
public sealed class AccountFrozenBlogsConsumerDefinition
    : ModuleConsumerDefinition<AccountFrozenBlogsConsumer, BlogsDbContext>;

/// <summary>Shows the personal blog of an unfrozen or restored account again (E03-11, ADR-0180).</summary>
public sealed class AccountUnfrozenBlogsConsumer(BlogsDbContext db) : IConsumer<AccountUnfrozen>
{
    public async Task Consume(ConsumeContext<AccountUnfrozen> context)
    {
        var account = context.Message.AccountId;
        if (await db.Subsites.SingleOrDefaultAsync(
                s => s.Type == SubsiteType.Personal && s.OwnerAccountId == account, context.CancellationToken)
            is { ErasedAt: null } blog)
        {
            blog.Unfreeze(context.Message.OccurredAt);
            await context.Publish(new BlogChanged(blog.Id, context.Message.OccurredAt), context.CancellationToken);
        }
    }
}

/// <summary>The inbox of the Blogs schema for <see cref="AccountUnfrozenBlogsConsumer"/> (ADR-0005).</summary>
public sealed class AccountUnfrozenBlogsConsumerDefinition
    : ModuleConsumerDefinition<AccountUnfrozenBlogsConsumer, BlogsDbContext>;
