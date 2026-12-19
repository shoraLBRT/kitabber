using MassTransit;
using Microsoft.EntityFrameworkCore;
using Platform.Messaging;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Identity.Contracts;
using Platform.Modules.Notifications.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Reactions.Contracts;

namespace Platform.Modules.Notifications;

/// <summary>A new comment notifies its parent's author, the post's author and the people it mentions (ADR-0092).</summary>
public sealed class CommentPostedNotificationsConsumer(NotificationWriter writer) : IConsumer<CommentPosted>
{
    public Task Consume(ConsumeContext<CommentPosted> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForComment(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="CommentPostedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class CommentPostedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<CommentPostedNotificationsConsumer, NotificationsDbContext>;

/// <summary>
/// An edit of a comment notifies the people it mentions anew (E09-11, ADR-0165); the Comments module named them and left
/// out the ones its author blocked, and the writer leaves out those who blocked the author.
/// </summary>
public sealed class CommentMentionsAddedNotificationsConsumer(NotificationWriter writer) : IConsumer<CommentMentionsAdded>
{
    public Task Consume(ConsumeContext<CommentMentionsAdded> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForCommentMentions(context.Message));
}

/// <summary>
/// The inbox of the Notifications schema for <see cref="CommentMentionsAddedNotificationsConsumer"/> (ADR-0005).
/// </summary>
public sealed class CommentMentionsAddedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<CommentMentionsAddedNotificationsConsumer, NotificationsDbContext>;

/// <summary>A thread the post's author deleted notifies the authors of its comments (E09-13, ADR-0184).</summary>
public sealed class CommentThreadDeletedNotificationsConsumer(NotificationWriter writer) : IConsumer<CommentThreadDeleted>
{
    public Task Consume(ConsumeContext<CommentThreadDeleted> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForCommentThreadDeleted(context.Message));
}

/// <summary>
/// The inbox of the Notifications schema for <see cref="CommentThreadDeletedNotificationsConsumer"/> (ADR-0005).
/// </summary>
public sealed class CommentThreadDeletedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<CommentThreadDeletedNotificationsConsumer, NotificationsDbContext>;

/// <summary>A reaction notifies the author of the post or the comment (ADR-0092).</summary>
public sealed class ReactionPutNotificationsConsumer(NotificationWriter writer) : IConsumer<ReactionPut>
{
    public Task Consume(ConsumeContext<ReactionPut> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForReaction(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="ReactionPutNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class ReactionPutNotificationsConsumerDefinition
    : ModuleConsumerDefinition<ReactionPutNotificationsConsumer, NotificationsDbContext>;

/// <summary>A subscription to a personal blog notifies its owner (ADR-0092).</summary>
public sealed class BlogSubscribedNotificationsConsumer(NotificationWriter writer) : IConsumer<BlogSubscribed>
{
    public Task Consume(ConsumeContext<BlogSubscribed> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForSubscription(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="BlogSubscribedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class BlogSubscribedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<BlogSubscribedNotificationsConsumer, NotificationsDbContext>;

/// <summary>A repost notifies the author of the original (E10-08, ADR-0117).</summary>
public sealed class PostRepostedNotificationsConsumer(NotificationWriter writer) : IConsumer<PostReposted>
{
    public Task Consume(ConsumeContext<PostReposted> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForRepost(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="PostRepostedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class PostRepostedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<PostRepostedNotificationsConsumer, NotificationsDbContext>;

/// <summary>Tells a person they are invited to be the co-author of a post (E07-13, ADR-0232).</summary>
public sealed class CoAuthorInvitedNotificationsConsumer(NotificationWriter writer) : IConsumer<CoAuthorInvited>
{
    public Task Consume(ConsumeContext<CoAuthorInvited> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForCoAuthorInvitation(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="CoAuthorInvitedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class CoAuthorInvitedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<CoAuthorInvitedNotificationsConsumer, NotificationsDbContext>;

/// <summary>A proposal of a channel's post notifies its author (E19-10, ADR-0243).</summary>
public sealed class TelegramPostProposedNotificationsConsumer(NotificationWriter writer) : IConsumer<TelegramPostProposed>
{
    public Task Consume(ConsumeContext<TelegramPostProposed> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForTelegramPostProposal(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="TelegramPostProposedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class TelegramPostProposedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<TelegramPostProposedNotificationsConsumer, NotificationsDbContext>;

/// <summary>
/// A proposal answered — published or skipped — takes its notification away (E19-10, ADR-0243): the buttons of an offer
/// that is over would lead nowhere, and a skipped proposal does not come back. The letter waiting for it goes with it.
/// </summary>
public sealed class TelegramPostProposalSettledNotificationsConsumer(NotificationsDbContext db)
    : IConsumer<TelegramPostProposalSettled>
{
    public async Task Consume(ConsumeContext<TelegramPostProposalSettled> context)
    {
        var settled = context.Message;
        var gone = await db.Notifications
            .Where(n => n.RecipientAccountId == settled.AuthorAccountId && n.Type == NotificationType.TelegramPostProposal
                && n.PostId == settled.PostId)
            .ToListAsync(context.CancellationToken);
        db.Notifications.RemoveRange(gone);
    }
}

/// <summary>The inbox of the Notifications schema for <see cref="TelegramPostProposalSettledNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class TelegramPostProposalSettledNotificationsConsumerDefinition
    : ModuleConsumerDefinition<TelegramPostProposalSettledNotificationsConsumer, NotificationsDbContext>;

/// <summary>An edit of a channel's post offered to its author notifies them (E19-11, ADR-0254).</summary>
public sealed class TelegramPostEditOfferedNotificationsConsumer(NotificationWriter writer) : IConsumer<TelegramPostEditOffered>
{
    public Task Consume(ConsumeContext<TelegramPostEditOffered> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForTelegramPostEdit(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="TelegramPostEditOfferedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class TelegramPostEditOfferedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<TelegramPostEditOfferedNotificationsConsumer, NotificationsDbContext>;

/// <summary>
/// An offered edit applied, dismissed or replaced by a newer one takes its notifications away (E19-11, ADR-0254): those of
/// the offer's moment and before.
/// </summary>
public sealed class TelegramPostEditSettledNotificationsConsumer(NotificationsDbContext db) : IConsumer<TelegramPostEditSettled>
{
    public async Task Consume(ConsumeContext<TelegramPostEditSettled> context)
    {
        var settled = context.Message;
        var gone = await db.Notifications
            .Where(n => n.RecipientAccountId == settled.AuthorAccountId && n.Type == NotificationType.TelegramPostEdit
                && n.PostId == settled.PostId && n.CreatedAt <= settled.OccurredAt)
            .ToListAsync(context.CancellationToken);
        db.Notifications.RemoveRange(gone);
    }
}

/// <summary>The inbox of the Notifications schema for <see cref="TelegramPostEditSettledNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class TelegramPostEditSettledNotificationsConsumerDefinition
    : ModuleConsumerDefinition<TelegramPostEditSettledNotificationsConsumer, NotificationsDbContext>;

/// <summary>An achievement notifies the person who earned it (E16-14c, ADR-0260).</summary>
public sealed class AchievementAwardedNotificationsConsumer(NotificationWriter writer)
    : IConsumer<Achievements.Contracts.AchievementAwarded>
{
    public Task Consume(ConsumeContext<Achievements.Contracts.AchievementAwarded> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForAchievement(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="AchievementAwardedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class AchievementAwardedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<AchievementAwardedNotificationsConsumer, NotificationsDbContext>;

/// <summary>An offer of a topic notifies the person it is offered to (E11-12, ADR-0121).</summary>
public sealed class TopicTransferOfferedNotificationsConsumer(NotificationWriter writer) : IConsumer<TopicTransferOffered>
{
    public Task Consume(ConsumeContext<TopicTransferOffered> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForTopicTransfer(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="TopicTransferOfferedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class TopicTransferOfferedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<TopicTransferOfferedNotificationsConsumer, NotificationsDbContext>;

/// <summary>
/// An administrator's action on a topic notifies the owner of a merged topic and both owners of a topic that changed
/// hands (E15-12, ADR-0176).
/// </summary>
public sealed class TopicAdministeredNotificationsConsumer(NotificationWriter writer) : IConsumer<TopicAdministered>
{
    public Task Consume(ConsumeContext<TopicAdministered> context) =>
        writer.AddAndAnnounceAsync(context, NotificationRules.ForTopicAdministered(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="TopicAdministeredNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class TopicAdministeredNotificationsConsumerDefinition
    : ModuleConsumerDefinition<TopicAdministeredNotificationsConsumer, NotificationsDbContext>;

/// <summary>
/// A new post notifies the subscribers of its blog or topic and of its author's personal blog who turned notifications on
/// (E11-04, ADR-0118); the Blogs module names them over its own tables.
/// </summary>
public sealed class PostPublishedNotificationsConsumer(NotificationWriter writer, IBlogSubscriptions subscriptions)
    : IConsumer<PostPublished>
{
    public async Task Consume(ConsumeContext<PostPublished> context)
    {
        var published = context.Message;
        var subscribers = await subscriptions.NewPostRecipientsAsync(
            published.BlogId, published.AuthorAccountId, context.CancellationToken);
        await writer.AddAndAnnounceAsync(context, NotificationRules.ForNewPost(published, subscribers));
    }
}

/// <summary>The inbox of the Notifications schema for <see cref="PostPublishedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class PostPublishedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<PostPublishedNotificationsConsumer, NotificationsDbContext>;

/// <summary>
/// The mentions of a post notify the owners of the personal blogs it names (E05-21, ADR-0148); the Blogs module tells
/// who owns them. The black list works both ways here: the recipient who blocked the author is left out by the writer,
/// and so is the person the author blocked — a mention is the author's choice, and it does not reach someone they keep
/// away.
/// </summary>
public sealed class PostMentionedNotificationsConsumer(
    NotificationWriter writer, IBlogOwners blogs, IEnumerable<INotificationSuppression> suppressions)
    : IConsumer<PostMentioned>
{
    public async Task Consume(ConsumeContext<PostMentioned> context)
    {
        var mentioned = context.Message;
        var ct = context.CancellationToken;
        var owners = new Dictionary<Guid, Guid>(
            await blogs.PersonalOwnersAsync([.. mentioned.MentionedBlogIds.Distinct()], ct));

        foreach (var suppression in suppressions)
        {
            var blockedByAuthor = await suppression.SuppressedActorsAsync(
                mentioned.AuthorAccountId, [.. owners.Values.Distinct()], ct);
            foreach (var blog in owners.Where(o => blockedByAuthor.Contains(o.Value)).Select(o => o.Key).ToList())
            {
                owners.Remove(blog);
            }
        }

        await writer.AddAndAnnounceAsync(context, NotificationRules.ForPostMention(mentioned, owners));
    }
}

/// <summary>The inbox of the Notifications schema for <see cref="PostMentionedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class PostMentionedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<PostMentionedNotificationsConsumer, NotificationsDbContext>;

/// <summary>
/// The first publication of a reply post notifies the original's author (E07-10, ADR-0163). The black list works both
/// ways, as for a mention: the author who blocked the replier is left out by the writer, and so is the author the
/// replier blocked.
/// </summary>
public sealed class PostRepliedNotificationsConsumer(
    NotificationWriter writer, IEnumerable<INotificationSuppression> suppressions)
    : IConsumer<PostReplied>
{
    public async Task Consume(ConsumeContext<PostReplied> context)
    {
        var replied = context.Message;
        foreach (var suppression in suppressions)
        {
            var blockedByReplier = await suppression.SuppressedActorsAsync(
                replied.ReplierAccountId, [replied.PostAuthorAccountId], context.CancellationToken);
            if (blockedByReplier.Contains(replied.PostAuthorAccountId))
            {
                return;
            }
        }

        await writer.AddAndAnnounceAsync(context, NotificationRules.ForPostReply(replied));
    }
}

/// <summary>The inbox of the Notifications schema for <see cref="PostRepliedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class PostRepliedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<PostRepliedNotificationsConsumer, NotificationsDbContext>;

/// <summary>
/// A sanction on a post notifies its author with the reason (E15-04, ADR-0169). The black list does not apply: the
/// notification is from «Модерация», not from a person.
/// </summary>
public sealed class PostSanctionedNotificationsConsumer(NotificationWriter writer)
    : IConsumer<Moderation.Contracts.PostSanctioned>
{
    public async Task Consume(ConsumeContext<Moderation.Contracts.PostSanctioned> context) =>
        await writer.AddAndAnnounceAsync(context, NotificationRules.ForSanction(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="PostSanctionedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class PostSanctionedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<PostSanctionedNotificationsConsumer, NotificationsDbContext>;

/// <summary>
/// A comment or an image the review queue took off notifies its author with the reason and the point of the rules
/// (E15-16, ADR-0190), from «Модерация».
/// </summary>
public sealed class ContentRejectedNotificationsConsumer(NotificationWriter writer)
    : IConsumer<Moderation.Contracts.ContentRejected>
{
    public async Task Consume(ConsumeContext<Moderation.Contracts.ContentRejected> context) =>
        await writer.AddAndAnnounceAsync(context, NotificationRules.ForContentRejected(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="ContentRejectedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class ContentRejectedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<ContentRejectedNotificationsConsumer, NotificationsDbContext>;

/// <summary>A sanction lifted notifies the post's author (E15-04, ADR-0169).</summary>
public sealed class PostSanctionLiftedNotificationsConsumer(NotificationWriter writer)
    : IConsumer<Moderation.Contracts.PostSanctionLifted>
{
    public async Task Consume(ConsumeContext<Moderation.Contracts.PostSanctionLifted> context) =>
        await writer.AddAndAnnounceAsync(context, NotificationRules.ForSanctionLifted(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="PostSanctionLiftedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class PostSanctionLiftedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<PostSanctionLiftedNotificationsConsumer, NotificationsDbContext>;

/// <summary>A ban notifies the banned account with the term and the reason (E15-05, ADR-0171); no black list.</summary>
public sealed class AccountRestrictedNotificationsConsumer(NotificationWriter writer)
    : IConsumer<Moderation.Contracts.AccountRestricted>
{
    public async Task Consume(ConsumeContext<Moderation.Contracts.AccountRestricted> context) =>
        await writer.AddAndAnnounceAsync(context, NotificationRules.ForRestriction(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="AccountRestrictedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class AccountRestrictedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<AccountRestrictedNotificationsConsumer, NotificationsDbContext>;

/// <summary>A decided appeal notifies who appealed of the final outcome (E15-21, ADR-0192).</summary>
public sealed class AppealDecidedNotificationsConsumer(NotificationWriter writer)
    : IConsumer<Moderation.Contracts.AppealDecided>
{
    public async Task Consume(ConsumeContext<Moderation.Contracts.AppealDecided> context) =>
        await writer.AddAndAnnounceAsync(context, NotificationRules.ForAppealDecided(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="AppealDecidedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class AppealDecidedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<AppealDecidedNotificationsConsumer, NotificationsDbContext>;

/// <summary>A ban lifted before its term notifies the account (E15-05, ADR-0171).</summary>
public sealed class AccountRestrictionLiftedNotificationsConsumer(NotificationWriter writer)
    : IConsumer<Moderation.Contracts.AccountRestrictionLifted>
{
    public async Task Consume(ConsumeContext<Moderation.Contracts.AccountRestrictionLifted> context) =>
        await writer.AddAndAnnounceAsync(context, NotificationRules.ForRestrictionLifted(context.Message));
}

/// <summary>The inbox of the Notifications schema for <see cref="AccountRestrictionLiftedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class AccountRestrictionLiftedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<AccountRestrictionLiftedNotificationsConsumer, NotificationsDbContext>;

/// <summary>
/// Erases the notifications of a deleted account (FR-ID-5, ADR-0087): those it received and those its actions caused,
/// the browsers it took push in (E12-06, ADR-0200) its settings (E12-05, ADR-0212),
/// the marks of its letters (E12-07, ADR-0213) and the threads it unsubscribed from (E12-08, ADR-0214). A repeat finds nothing and does nothing.
/// </summary>
public sealed class AccountDeletedNotificationsConsumer(NotificationsDbContext db) : IConsumer<AccountDeleted>
{
    public async Task Consume(ConsumeContext<AccountDeleted> context)
    {
        var account = context.Message.AccountId;
        var gone = await db.Notifications
            .Where(n => n.RecipientAccountId == account || n.ActorAccountId == account)
            .ToListAsync(context.CancellationToken);
        db.Notifications.RemoveRange(gone);
        var browsers = await db.PushSubscriptions
            .Where(s => s.AccountId == account)
            .ToListAsync(context.CancellationToken);
        db.PushSubscriptions.RemoveRange(browsers);
        var choices = await db.Choices
            .Where(c => c.AccountId == account)
            .ToListAsync(context.CancellationToken);
        db.Choices.RemoveRange(choices);
        // The mails that wait go with their notifications (E12-07, ADR-0213).
        var mails = await db.MailStates
            .Where(s => s.AccountId == account)
            .ToListAsync(context.CancellationToken);
        db.MailStates.RemoveRange(mails);
        var threads = await db.MutedThreads
            .Where(m => m.AccountId == account)
            .ToListAsync(context.CancellationToken);
        db.MutedThreads.RemoveRange(threads);
    }
}

/// <summary>The inbox of the Notifications schema for <see cref="AccountDeletedNotificationsConsumer"/> (ADR-0005).</summary>
public sealed class AccountDeletedNotificationsConsumerDefinition
    : ModuleConsumerDefinition<AccountDeletedNotificationsConsumer, NotificationsDbContext>;
