using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Posts.Contracts;

namespace Platform.Modules.Achievements;

// The consumers learn what people do only from the other modules' events (ADR-0092, ADR-0260); each saves its changes
// with its inbox record (ADR-0005). A counting consumer takes one message at a time: two contributions counted at once
// could each miss the other and skip a threshold. Their names carry the module's: the queue is named after the consumer.

/// <summary>A published post counts towards the author's posts (E16-14, ADR-0260).</summary>
public sealed class AchievementsPostPublishedConsumer(AchievementAwards awards) : IConsumer<PostPublished>
{
    public Task Consume(ConsumeContext<PostPublished> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var post = context.Message;
        return awards.CountAsync(
            post.AuthorAccountId, AchievementMetric.PostsPublished, post.PostId, post.OccurredAt, context.CancellationToken);
    }
}

/// <summary>The inbox of the Achievements schema for <see cref="AchievementsPostPublishedConsumer"/>.</summary>
public sealed class AchievementsPostPublishedConsumerDefinition
    : ModuleConsumerDefinition<AchievementsPostPublishedConsumer, AchievementsDbContext>
{
    // One message at a time: each metric has only this consumer, so a count is never read past a concurrent one.
    public AchievementsPostPublishedConsumerDefinition() => ConcurrentMessageLimit = 1;
}

/// <summary>A written comment counts towards its author's comments (E16-14, ADR-0260).</summary>
public sealed class AchievementsCommentPostedConsumer(AchievementAwards awards) : IConsumer<CommentPosted>
{
    public Task Consume(ConsumeContext<CommentPosted> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var comment = context.Message;
        return awards.CountAsync(
            comment.AuthorAccountId, AchievementMetric.CommentsWritten, comment.CommentId, comment.OccurredAt,
            context.CancellationToken);
    }
}

/// <summary>The inbox of the Achievements schema for <see cref="AchievementsCommentPostedConsumer"/>.</summary>
public sealed class AchievementsCommentPostedConsumerDefinition
    : ModuleConsumerDefinition<AchievementsCommentPostedConsumer, AchievementsDbContext>
{
    // One message at a time: each metric has only this consumer, so a count is never read past a concurrent one.
    public AchievementsCommentPostedConsumerDefinition() => ConcurrentMessageLimit = 1;
}

/// <summary>
/// A subscriber of a personal blog counts towards its owner's readers (E16-14, ADR-0260); a topic's subscribers and the
/// owner subscribing to themselves do not.
/// </summary>
public sealed class AchievementsBlogSubscribedConsumer(AchievementAwards awards) : IConsumer<BlogSubscribed>
{
    public Task Consume(ConsumeContext<BlogSubscribed> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var subscription = context.Message;
        return subscription is { Kind: BlogKind.Personal, OwnerAccountId: { } owner } && owner != subscription.SubscriberAccountId
            ? awards.CountAsync(
                owner, AchievementMetric.SubscribersGained, subscription.SubscriberAccountId, subscription.OccurredAt,
                context.CancellationToken)
            : Task.CompletedTask;
    }
}

/// <summary>The inbox of the Achievements schema for <see cref="AchievementsBlogSubscribedConsumer"/>.</summary>
public sealed class AchievementsBlogSubscribedConsumerDefinition
    : ModuleConsumerDefinition<AchievementsBlogSubscribedConsumer, AchievementsDbContext>
{
    // One message at a time: each metric has only this consumer, so a count is never read past a concurrent one.
    public AchievementsBlogSubscribedConsumerDefinition() => ConcurrentMessageLimit = 1;
}

/// <summary>
/// Erases what a deleted account earned and the contributions counted for it (FR-ID-5, ADR-0087). Its subscriptions to
/// others stay counted: the subject is only an identifier and tells nothing about the person.
/// </summary>
public sealed class AchievementsAccountDeletedConsumer(AchievementsDbContext db) : IConsumer<AccountDeleted>
{
    public async Task Consume(ConsumeContext<AccountDeleted> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var account = context.Message.AccountId;
        db.Awards.RemoveRange(await db.Awards.Where(w => w.AccountId == account).ToListAsync(context.CancellationToken));
        db.Contributions.RemoveRange(
            await db.Contributions.Where(c => c.AccountId == account).ToListAsync(context.CancellationToken));
    }
}

/// <summary>The inbox of the Achievements schema for <see cref="AchievementsAccountDeletedConsumer"/>.</summary>
public sealed class AchievementsAccountDeletedConsumerDefinition
    : ModuleConsumerDefinition<AchievementsAccountDeletedConsumer, AchievementsDbContext>;
