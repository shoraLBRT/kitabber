using Platform.Modules.Achievements.Contracts;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Moderation.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Reactions.Contracts;

namespace Platform.Modules.Notifications;

/// <summary>A notification the rules ask for, before the black list and the repeats are checked.</summary>
/// <param name="RecipientAccountId">Who is notified.</param>
/// <param name="Type">What about.</param>
/// <param name="ActorAccountId">Who acted.</param>
/// <param name="SourceKey">The action; one action notifies one person once.</param>
/// <param name="OccurredAt">When the action happened.</param>
/// <param name="PostId">The post, when there is one.</param>
/// <param name="CommentId">The comment, when there is one.</param>
/// <param name="BlogId">The blog, for a subscription.</param>
/// <param name="ReactionKind">The reaction, for a reaction.</param>
/// <param name="Sanction">The sanction, for a moderation notification.</param>
/// <param name="Reason">The reason's name, for a sanction put.</param>
/// <param name="ReasonNote">The moderator's words, for a sanction put.</param>
/// <param name="Until">The term of a ban.</param>
/// <param name="Rule">The point of the rules of the reason, for a sanction put (E15-16, ADR-0190).</param>
/// <param name="Achievement">The name of the achievement earned (E16-14c, ADR-0260).</param>
public sealed record NotificationDraft(
    Guid RecipientAccountId,
    NotificationType Type,
    Guid ActorAccountId,
    string SourceKey,
    DateTimeOffset OccurredAt,
    Guid? PostId = null,
    Guid? CommentId = null,
    Guid? BlogId = null,
    string? ReactionKind = null,
    string? Sanction = null,
    string? Reason = null,
    string? ReasonNote = null,
    DateTimeOffset? Until = null,
    string? Rule = null,
    string? Achievement = null);

/// <summary>
/// Who is notified about an event, apart from the database (ADR-0092). Nobody is notified about their own action, and
/// one action notifies a person once: a comment that is a reply to the recipient, under the recipient's post and
/// mentioning the recipient is one notification — a reply first, then a comment on the post, then a mention.
/// </summary>
public static class NotificationRules
{
    /// <summary>The notifications of a new comment: its parent's author, the post's author, the people it mentions.</summary>
    public static IReadOnlyList<NotificationDraft> ForComment(CommentPosted posted)
    {
        ArgumentNullException.ThrowIfNull(posted);
        var key = $"comment:{posted.CommentId:N}";
        var notified = new HashSet<Guid> { posted.AuthorAccountId };
        var drafts = new List<NotificationDraft>();

        void Add(Guid? recipient, NotificationType type)
        {
            if (recipient is { } account && notified.Add(account))
            {
                drafts.Add(new NotificationDraft(
                    account, type, posted.AuthorAccountId, key, posted.OccurredAt, posted.PostId, posted.CommentId));
            }
        }

        Add(posted.ParentAuthorAccountId, NotificationType.CommentReply);
        Add(posted.PostAuthorAccountId, NotificationType.PostComment);
        foreach (var mentioned in posted.MentionedAccountIds ?? [])
        {
            Add(mentioned, NotificationType.Mention);
        }

        return drafts;
    }

    /// <summary>
    /// The notifications of the people an edit of a comment mentions anew (E09-11, ADR-0165). The key is the comment's,
    /// as for <see cref="ForComment"/>: a person the comment already notified — as the addressee of the reply, the
    /// post's author or a mention — is not notified again, and a mention removed and written back notifies once.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForCommentMentions(CommentMentionsAdded added)
    {
        ArgumentNullException.ThrowIfNull(added);
        var key = $"comment:{added.CommentId:N}";
        return
        [
            .. (added.MentionedAccountIds ?? [])
                .Where(account => account != added.AuthorAccountId)
                .Distinct()
                .Select(account => new NotificationDraft(
                    account,
                    NotificationType.Mention,
                    added.AuthorAccountId,
                    key,
                    added.OccurredAt,
                    added.PostId,
                    added.CommentId)),
        ];
    }

    /// <summary>
    /// The notification of a reaction: the author of the post or the comment. The key is the person and the target,
    /// whatever the reaction, so taking a reaction back and putting it again, or changing it, notifies once.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForReaction(ReactionPut put)
    {
        ArgumentNullException.ThrowIfNull(put);
        if (put.TargetAuthorAccountId == put.AccountId)
        {
            return [];
        }

        var onComment = string.Equals(put.Target, "comment", StringComparison.Ordinal);
        return
        [
            new NotificationDraft(
                put.TargetAuthorAccountId,
                NotificationType.Reaction,
                put.AccountId,
                $"reaction:{put.Target}:{put.TargetId:N}:{put.AccountId:N}",
                put.OccurredAt,
                PostId: put.PostId,
                CommentId: onComment ? put.TargetId : null,
                ReactionKind: put.Kind),
        ];
    }

    /// <summary>
    /// The notification of a sanction on a post (E15-04, ADR-0169): its author, with the kind and the reason. No actor
    /// is named (<see cref="Guid.Empty"/>): the author hears from «Модерация», not from a moderator by name. The key is
    /// the sanction, so a repeated event notifies once.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForSanction(PostSanctioned sanctioned)
    {
        ArgumentNullException.ThrowIfNull(sanctioned);
        return
        [
            new NotificationDraft(
                sanctioned.AuthorAccountId,
                NotificationType.ModerationSanction,
                Guid.Empty,
                $"sanction:{sanctioned.SanctionId:N}",
                sanctioned.OccurredAt,
                PostId: sanctioned.PostId,
                CommentId: sanctioned.CommentId,
                Sanction: sanctioned.Kind,
                Reason: sanctioned.Reason,
                ReasonNote: sanctioned.Note,
                Rule: sanctioned.Rule),
        ];
    }

    /// <summary>
    /// The notification of a ban (E15-05, ADR-0171): the banned account, with the kind, the term and the reason, from
    /// «Модерация». The key is the ban, so a repeated event notifies once.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForRestriction(AccountRestricted restricted)
    {
        ArgumentNullException.ThrowIfNull(restricted);
        return
        [
            new NotificationDraft(
                restricted.AccountId,
                NotificationType.AccountRestricted,
                Guid.Empty,
                $"ban:{restricted.BanId:N}",
                restricted.OccurredAt,
                Sanction: restricted.Kind,
                Reason: restricted.Reason,
                ReasonNote: restricted.Note,
                Until: restricted.Until,
                Rule: restricted.Rule),
        ];
    }

    /// <summary>
    /// The notification of a comment or an image the review queue took off (E15-16, ADR-0190): its author, with the
    /// content kind, the reason and the point of the rules, from «Модерация». The key is the item of the queue, so a
    /// repeated event notifies once; what put the content in the queue is not told.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForContentRejected(ContentRejected rejected)
    {
        ArgumentNullException.ThrowIfNull(rejected);
        return
        [
            new NotificationDraft(
                rejected.AuthorAccountId,
                NotificationType.ModerationContentRejected,
                Guid.Empty,
                $"review:{rejected.ItemId:N}",
                rejected.OccurredAt,
                PostId: rejected.PostId,
                CommentId: rejected.CommentId,
                Sanction: rejected.ContentKind,
                Reason: rejected.Reason,
                Rule: rejected.Rule),
        ];
    }

    /// <summary>
    /// The notification of a decided appeal (E15-21, ADR-0192): who appealed, with the kind of the sanction or the ban,
    /// the post of a sanction and the moderator's answer, from «Модерация». The key is the appeal, so a repeated event
    /// notifies once; an overturned decision tells of the lift itself, without a second row of a lift.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForAppealDecided(AppealDecided decided)
    {
        ArgumentNullException.ThrowIfNull(decided);
        return
        [
            new NotificationDraft(
                decided.AuthorAccountId,
                decided.Overturned ? NotificationType.ModerationAppealOverturned : NotificationType.ModerationAppealUpheld,
                Guid.Empty,
                $"appeal:{decided.AppealId:N}",
                decided.OccurredAt,
                PostId: decided.PostId,
                CommentId: decided.CommentId,
                Sanction: decided.Kind,
                ReasonNote: decided.Answer),
        ];
    }

    /// <summary>The notification of a ban lifted before its term (E15-05, ADR-0171), from «Модерация».</summary>
    public static IReadOnlyList<NotificationDraft> ForRestrictionLifted(AccountRestrictionLifted lifted)
    {
        ArgumentNullException.ThrowIfNull(lifted);
        return
        [
            new NotificationDraft(
                lifted.AccountId,
                NotificationType.AccountRestrictionLifted,
                Guid.Empty,
                $"ban-lifted:{lifted.BanId:N}",
                lifted.OccurredAt,
                Sanction: lifted.Kind),
        ];
    }

    /// <summary>The notification of a sanction lifted (E15-04, ADR-0169): its author, from «Модерация».</summary>
    public static IReadOnlyList<NotificationDraft> ForSanctionLifted(PostSanctionLifted lifted)
    {
        ArgumentNullException.ThrowIfNull(lifted);
        return
        [
            new NotificationDraft(
                lifted.AuthorAccountId,
                NotificationType.ModerationSanctionLifted,
                Guid.Empty,
                $"sanction-lifted:{lifted.SanctionId:N}",
                lifted.OccurredAt,
                PostId: lifted.PostId,
                CommentId: lifted.CommentId,
                Sanction: lifted.Kind),
        ];
    }

    /// <summary>
    /// The notification of a reply post (E07-10, ADR-0163): the original's author, about the reply, so the row leads to
    /// it. The key is the reply: it is notified once, whatever happens to it later. No one is told of their own reply.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForPostReply(PostReplied replied)
    {
        ArgumentNullException.ThrowIfNull(replied);
        if (replied.PostAuthorAccountId == replied.ReplierAccountId)
        {
            return [];
        }

        return
        [
            new NotificationDraft(
                replied.PostAuthorAccountId,
                NotificationType.PostReply,
                replied.ReplierAccountId,
                $"post-reply:{replied.ReplyId:N}",
                replied.OccurredAt,
                PostId: replied.ReplyId),
        ];
    }

    /// <summary>
    /// The notification of a repost (E10-08, ADR-0117): the original's author, about their post. The key is the post and
    /// the reposter, so deleting a repost and reposting again notifies once.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForRepost(PostReposted reposted)
    {
        ArgumentNullException.ThrowIfNull(reposted);
        if (reposted.PostAuthorAccountId == reposted.ReposterAccountId)
        {
            return [];
        }

        return
        [
            new NotificationDraft(
                reposted.PostAuthorAccountId,
                NotificationType.Repost,
                reposted.ReposterAccountId,
                $"repost:{reposted.PostId:N}:{reposted.ReposterAccountId:N}",
                reposted.OccurredAt,
                PostId: reposted.PostId),
        ];
    }

    /// <summary>
    /// The notification of a proposal of a channel's post (E19-10, FR-TG-4, ADR-0243): the author, about their draft, the
    /// author as the actor — the one case of a person notified of what came «from» themselves: the action is Telegram's.
    /// The key is the draft, so a repeated event notifies once.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForTelegramPostProposal(TelegramPostProposed proposed)
    {
        ArgumentNullException.ThrowIfNull(proposed);
        return
        [
            new NotificationDraft(
                proposed.AuthorAccountId,
                NotificationType.TelegramPostProposal,
                proposed.AuthorAccountId,
                $"telegram-proposal:{proposed.PostId:N}",
                proposed.OccurredAt,
                PostId: proposed.PostId,
                BlogId: proposed.BlogId),
        ];
    }

    /// <summary>
    /// The notification of an edit of a channel's post offered instead of overwriting the author's own edit (E19-11,
    /// ADR-0254): the author, about the post, from «Telegram». The key is the post and the moment, so each new edit of the
    /// channel notifies again; the one it replaces is taken away.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForTelegramPostEdit(TelegramPostEditOffered offered)
    {
        ArgumentNullException.ThrowIfNull(offered);
        return
        [
            new NotificationDraft(
                offered.AuthorAccountId,
                NotificationType.TelegramPostEdit,
                offered.AuthorAccountId,
                $"telegram-edit:{offered.PostId:N}:{offered.OccurredAt.ToUnixTimeMilliseconds()}",
                offered.OccurredAt,
                PostId: offered.PostId,
                BlogId: offered.BlogId),
        ];
    }

    /// <summary>
    /// The notification of an achievement (E16-14c, ADR-0260): who earned it, with its name; they are the actor too, as for
    /// a proposal of their channel's post, so the row leads to their own blog. The key is the rule, so an achievement
    /// notifies a person once.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForAchievement(AchievementAwarded awarded)
    {
        ArgumentNullException.ThrowIfNull(awarded);
        return
        [
            new NotificationDraft(
                awarded.AccountId,
                NotificationType.AchievementAwarded,
                awarded.AccountId,
                $"achievement:{awarded.Key}",
                awarded.OccurredAt,
                Achievement: awarded.Title),
        ];
    }

    /// <summary>
    /// The notification of an invitation to be a co-author (E07-13, ADR-0232): the invited person, about the post. The key is
    /// the post and the person, so inviting again after an answer or a withdrawal never notifies twice.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForCoAuthorInvitation(CoAuthorInvited invited)
    {
        ArgumentNullException.ThrowIfNull(invited);
        if (invited.InvitedAccountId == invited.AuthorAccountId)
        {
            return [];
        }

        return
        [
            new NotificationDraft(
                invited.InvitedAccountId,
                NotificationType.CoAuthorInvitation,
                invited.AuthorAccountId,
                $"co-author:{invited.PostId:N}",
                invited.OccurredAt,
                PostId: invited.PostId),
        ];
    }

    /// <summary>
    /// The notifications of a new post (E11-04, ADR-0118): each subscriber who turned notifications on, about the post,
    /// the author as the actor. The key is the post, so a repeated event notifies once; the author is never notified.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForNewPost(PostPublished published, IEnumerable<Guid> subscribers)
    {
        ArgumentNullException.ThrowIfNull(published);
        ArgumentNullException.ThrowIfNull(subscribers);
        var key = $"post:{published.PostId:N}";
        return
        [
            .. subscribers.Where(s => s != published.AuthorAccountId).Distinct().Select(s => new NotificationDraft(
                s,
                NotificationType.SubscriptionPost,
                published.AuthorAccountId,
                key,
                published.OccurredAt,
                PostId: published.PostId,
                BlogId: published.BlogId)),
        ];
    }

    /// <summary>
    /// The notifications of the mentions of a post (E05-21, ADR-0148): the owner of each personal blog mentioned, about
    /// the post, the author as the actor; a topic notifies no one, the author is never notified. The key is the post, so
    /// a repeated event, or a mention removed by an edit and written again, notifies once.
    /// </summary>
    /// <param name="mentioned">The event.</param>
    /// <param name="owners">The owners of the personal blogs among the mentioned ones, by blog.</param>
    public static IReadOnlyList<NotificationDraft> ForPostMention(
        PostMentioned mentioned, IReadOnlyDictionary<Guid, Guid> owners)
    {
        ArgumentNullException.ThrowIfNull(mentioned);
        ArgumentNullException.ThrowIfNull(owners);
        var key = $"post-mention:{mentioned.PostId:N}";
        return
        [
            .. mentioned.MentionedBlogIds
                .Where(owners.ContainsKey)
                .Select(blog => (Blog: blog, Owner: owners[blog]))
                .Where(m => m.Owner != mentioned.AuthorAccountId)
                .DistinctBy(m => m.Owner)
                .Select(m => new NotificationDraft(
                    m.Owner,
                    NotificationType.PostMention,
                    mentioned.AuthorAccountId,
                    key,
                    mentioned.OccurredAt,
                    PostId: mentioned.PostId,
                    BlogId: m.Blog)),
        ];
    }

    /// <summary>
    /// The notification of an offer of a topic (E11-12, ADR-0121): the recipient learns it from the owner. The key is the
    /// offer, so a repeated event notifies once and a new offer after a declined one notifies again.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForTopicTransfer(TopicTransferOffered offered)
    {
        ArgumentNullException.ThrowIfNull(offered);
        if (offered.ToAccountId == offered.FromAccountId)
        {
            return [];
        }

        return
        [
            new NotificationDraft(
                offered.ToAccountId,
                NotificationType.TopicTransferOffer,
                offered.FromAccountId,
                $"topic-transfer:{offered.TopicId:N}:{offered.OccurredAt.UtcTicks}",
                offered.OccurredAt,
                BlogId: offered.TopicId),
        ];
    }

    /// <summary>
    /// The notifications of a thread the post's author deleted (E09-13, ADR-0184): each author of a deleted comment once,
    /// named the post's author and pointed at the post, never at the comment that is gone. The key is the thread, so a
    /// repeated event notifies once.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForCommentThreadDeleted(CommentThreadDeleted deleted)
    {
        ArgumentNullException.ThrowIfNull(deleted);
        var key = $"comment-thread:{deleted.CommentId:N}";
        return
        [
            .. deleted.AuthorAccountIds
                .Where(author => author != deleted.PostAuthorAccountId)
                .Distinct()
                .Select(author => new NotificationDraft(
                    author,
                    NotificationType.CommentThreadDeleted,
                    deleted.PostAuthorAccountId,
                    key,
                    deleted.OccurredAt,
                    deleted.PostId)),
        ];
    }

    /// <summary>
    /// The notifications of an administrator's action on a topic (E15-12, ADR-0176), from the administration with no
    /// actor named: the owner of a merged topic learns where it went; when a topic changes hands, the new owner and the
    /// former one learn it. Hiding, showing and renaming notify no one. The key is the action, so a repeated event
    /// notifies once.
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForTopicAdministered(TopicAdministered action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var key = $"topic-admin:{action.TopicId:N}:{action.Action}:{action.OccurredAt.UtcTicks}";
        return action switch
        {
            { Action: TopicAdminActions.Merge, OwnerAccountId: { } owner, IntoTopicId: { } into }
                when owner != action.ActorAccountId =>
            [
                new NotificationDraft(owner, NotificationType.TopicMerged, Guid.Empty, key, action.OccurredAt, BlogId: into),
            ],
            { Action: TopicAdminActions.ChangeOwner, OwnerAccountId: { } owner } =>
            [
                .. owner != action.ActorAccountId
                    ? [new NotificationDraft(
                        owner, NotificationType.TopicOwnerAssigned, Guid.Empty, key, action.OccurredAt, BlogId: action.TopicId)]
                    : Array.Empty<NotificationDraft>(),
                .. action.FormerOwnerAccountId is { } former && former != owner && former != action.ActorAccountId
                    ? [new NotificationDraft(
                        former, NotificationType.TopicOwnerRemoved, Guid.Empty, key, action.OccurredAt, BlogId: action.TopicId)]
                    : Array.Empty<NotificationDraft>(),
            ],
            _ => [],
        };
    }

    /// <summary>
    /// The notification of a subscription: the owner of a personal blog learns about a new subscriber, once per
    /// subscriber. A subscription to a topic notifies no one (ADR-0092, a proposal).
    /// </summary>
    public static IReadOnlyList<NotificationDraft> ForSubscription(BlogSubscribed subscribed)
    {
        ArgumentNullException.ThrowIfNull(subscribed);
        if (subscribed.Kind != BlogKind.Personal
            || subscribed.OwnerAccountId is not { } owner
            || owner == subscribed.SubscriberAccountId)
        {
            return [];
        }

        return
        [
            new NotificationDraft(
                owner,
                NotificationType.NewSubscriber,
                subscribed.SubscriberAccountId,
                $"subscriber:{subscribed.BlogId:N}:{subscribed.SubscriberAccountId:N}",
                subscribed.OccurredAt,
                BlogId: subscribed.BlogId),
        ];
    }
}
