using Platform.Modules.Achievements.Contracts;
using Platform.Modules.Blogs.Contracts;
using Platform.Modules.Comments.Contracts;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Reactions.Contracts;

namespace Platform.Modules.Notifications.IntegrationTests;

/// <summary>E12-01 (FR-NOTIFY, ADR-0092): who an event notifies, apart from the database.</summary>
public sealed class NotificationRulesTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _postAuthor = Guid.CreateVersion7(_at.AddDays(-3));
    private static readonly Guid _parentAuthor = Guid.CreateVersion7(_at.AddDays(-2));
    private static readonly Guid _actor = Guid.CreateVersion7(_at.AddDays(-1));
    private static readonly Guid _mentioned = Guid.CreateVersion7(_at.AddHours(-1));

    [Fact]
    public void ReplyNotifiesTheParentAuthorAndThePostAuthorOnce()
    {
        var posted = Comment(parentAuthor: _parentAuthor, mentioned: [_mentioned, _parentAuthor]);

        var drafts = NotificationRules.ForComment(posted);

        Assert.Equal(
            [(_parentAuthor, NotificationType.CommentReply), (_postAuthor, NotificationType.PostComment),
                (_mentioned, NotificationType.Mention)],
            drafts.Select(d => (d.RecipientAccountId, d.Type)));
        Assert.All(drafts, d =>
        {
            Assert.Equal(_actor, d.ActorAccountId);
            Assert.Equal($"comment:{posted.CommentId:N}", d.SourceKey);
            Assert.Equal(posted.PostId, d.PostId);
            Assert.Equal(posted.CommentId, d.CommentId);
            Assert.Equal(_at, d.OccurredAt);
        });
    }

    [Fact]
    public void EditMentionsNotifyUnderTheCommentsKeyButNotTheAuthor()
    {
        var comment = Guid.CreateVersion7(_at);
        var added = new CommentMentionsAdded(
            comment, Guid.CreateVersion7(_at), _actor, [_mentioned, _actor, _mentioned], _at);

        var draft = Assert.Single(NotificationRules.ForCommentMentions(added));

        Assert.Equal(
            (_mentioned, NotificationType.Mention, _actor, (Guid?)added.PostId, (Guid?)comment, $"comment:{comment:N}"),
            (draft.RecipientAccountId, draft.Type, draft.ActorAccountId, draft.PostId, draft.CommentId, draft.SourceKey));
    }

    [Fact]
    public void NobodyIsNotifiedAboutTheirOwnComment()
    {
        // The post's author replies to their own comment and mentions themselves.
        var posted = Comment(author: _postAuthor, parentAuthor: _postAuthor, mentioned: [_postAuthor]);

        Assert.Empty(NotificationRules.ForComment(posted));
    }

    [Fact]
    public void ReplyToTheAuthorsOwnCommentUnderTheirPostIsAReply()
    {
        var posted = Comment(parentAuthor: _postAuthor);

        var draft = Assert.Single(NotificationRules.ForComment(posted));
        Assert.Equal((_postAuthor, NotificationType.CommentReply), (draft.RecipientAccountId, draft.Type));
    }

    [Fact]
    public void ReactionNotifiesTheAuthorOncePerPersonAndTarget()
    {
        var comment = Guid.CreateVersion7(_at);
        var put = new ReactionPut("comment", comment, Guid.CreateVersion7(_at), _parentAuthor, _actor, "like", _at);

        var draft = Assert.Single(NotificationRules.ForReaction(put));

        Assert.Equal(NotificationType.Reaction, draft.Type);
        Assert.Equal(_parentAuthor, draft.RecipientAccountId);
        Assert.Equal(comment, draft.CommentId);
        Assert.Equal(put.PostId, draft.PostId);
        Assert.Equal("like", draft.ReactionKind);
        // The key does not name the reaction: changing it, or putting it again, is the same action.
        Assert.Equal(
            draft.SourceKey,
            Assert.Single(NotificationRules.ForReaction(put with { Kind = "other", OccurredAt = _at.AddHours(1) })).SourceKey);
        Assert.Empty(NotificationRules.ForReaction(put with { AccountId = _parentAuthor }));
    }

    [Fact]
    public void ReactionOnAPostNamesNoComment()
    {
        var post = Guid.CreateVersion7(_at);

        var draft = Assert.Single(NotificationRules.ForReaction(
            new ReactionPut("post", post, post, _postAuthor, _actor, "like", _at)));

        Assert.Equal(post, draft.PostId);
        Assert.Null(draft.CommentId);
    }

    [Fact]
    public void OnlyASubscriptionToAPersonalBlogNotifiesItsOwner()
    {
        var blog = Guid.CreateVersion7(_at);
        var subscribed = new BlogSubscribed(blog, BlogKind.Personal, _postAuthor, _actor, _at);

        var draft = Assert.Single(NotificationRules.ForSubscription(subscribed));
        Assert.Equal((_postAuthor, NotificationType.NewSubscriber, _actor, blog), (draft.RecipientAccountId, draft.Type,
            draft.ActorAccountId, draft.BlogId));

        Assert.Empty(NotificationRules.ForSubscription(subscribed with { Kind = BlogKind.Topic }));
        Assert.Empty(NotificationRules.ForSubscription(subscribed with { OwnerAccountId = null }));
        Assert.Empty(NotificationRules.ForSubscription(subscribed with { SubscriberAccountId = _postAuthor }));
    }

    // E07-10, ADR-0163: a reply post notifies the original's author about the reply, once per reply; not oneself.
    [Fact]
    public void ReplyPostNotifiesTheOriginalsAuthorAboutTheReply()
    {
        var post = Guid.CreateVersion7(_at.AddDays(-3));
        var reply = Guid.CreateVersion7(_at);
        var replied = new PostReplied(reply, post, _postAuthor, _actor, _at);

        var draft = Assert.Single(NotificationRules.ForPostReply(replied));

        Assert.Equal((_postAuthor, NotificationType.PostReply, _actor, reply), (draft.RecipientAccountId, draft.Type,
            draft.ActorAccountId, draft.PostId));
        Assert.Equal(_at, draft.OccurredAt);
        Assert.Equal(draft.SourceKey, Assert.Single(NotificationRules.ForPostReply(replied)).SourceKey);
        Assert.NotEqual(draft.SourceKey, Assert.Single(NotificationRules.ForPostReply(
            replied with { ReplyId = Guid.CreateVersion7(_at.AddHours(1)) })).SourceKey);
        Assert.Empty(NotificationRules.ForPostReply(replied with { ReplierAccountId = _postAuthor }));
    }

    // E15-04, ADR-0169.
    [Fact]
    public void SanctionNotifiesTheAuthorWithTheReasonFromNoOne()
    {
        var post = Guid.CreateVersion7(_at.AddDays(-1));
        var sanction = Guid.CreateVersion7(_at);
        var sanctioned = new Moderation.Contracts.PostSanctioned(
            sanction, post, _postAuthor, "unpublishing", "Спам и обман", "Ссылки на казино", _at, "4");

        var draft = Assert.Single(NotificationRules.ForSanction(sanctioned));

        Assert.Equal((_postAuthor, NotificationType.ModerationSanction, Guid.Empty, post), (draft.RecipientAccountId,
            draft.Type, draft.ActorAccountId, draft.PostId));
        Assert.Equal(("unpublishing", "Спам и обман", "Ссылки на казино", "4"), (draft.Sanction, draft.Reason,
            draft.ReasonNote, draft.Rule));
        var lifted = Assert.Single(NotificationRules.ForSanctionLifted(
            new Moderation.Contracts.PostSanctionLifted(sanction, post, _postAuthor, "unpublishing", _at.AddHours(1))));
        Assert.Equal((_postAuthor, NotificationType.ModerationSanctionLifted, "unpublishing"), (lifted.RecipientAccountId,
            lifted.Type, lifted.Sanction));
        Assert.Null(lifted.Reason);
        Assert.NotEqual(draft.SourceKey, lifted.SourceKey);
    }

    // E15-04b, ADR-0225.
    [Fact]
    public void SanctionOfACommentNamesTheCommentWhenPutAndWhenLifted()
    {
        var (post, comment, sanction) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var put = Assert.Single(NotificationRules.ForSanction(new Moderation.Contracts.PostSanctioned(
            sanction, post, _postAuthor, "comment_deletion", "Спам и обман", null, _at, "4", comment)));
        var lifted = Assert.Single(NotificationRules.ForSanctionLifted(new Moderation.Contracts.PostSanctionLifted(
            sanction, post, _postAuthor, "comment_deletion", _at, comment)));

        Assert.Equal((post, comment, "comment_deletion"), (put.PostId, put.CommentId, put.Sanction));
        Assert.Equal((post, comment, "comment_deletion"), (lifted.PostId, lifted.CommentId, lifted.Sanction));
    }

    // E15-05, ADR-0171.
    [Fact]
    public void BanNotifiesTheAccountWithTheTermAndTheReasonFromNoOne()
    {
        var ban = Guid.CreateVersion7(_at);
        var until = _at.AddDays(7);
        var restricted = new Moderation.Contracts.AccountRestricted(
            ban, _postAuthor, "general", until, "Спам и обман", "Рассылка", _at, "4");

        var draft = Assert.Single(NotificationRules.ForRestriction(restricted));

        Assert.Equal((_postAuthor, NotificationType.AccountRestricted, Guid.Empty, (Guid?)null), (draft.RecipientAccountId,
            draft.Type, draft.ActorAccountId, draft.PostId));
        Assert.Equal(("general", "Спам и обман", "Рассылка", (DateTimeOffset?)until, "4"), (draft.Sanction, draft.Reason,
            draft.ReasonNote, draft.Until, draft.Rule));
        var lifted = Assert.Single(NotificationRules.ForRestrictionLifted(
            new Moderation.Contracts.AccountRestrictionLifted(ban, _postAuthor, "general", _at.AddHours(1))));
        Assert.Equal((NotificationType.AccountRestrictionLifted, "general"), (lifted.Type, lifted.Sanction));
        Assert.Null(lifted.Until);
        Assert.NotEqual(draft.SourceKey, lifted.SourceKey);
    }

    // E15-16, ADR-0190.
    [Fact]
    public void ContentTakenOffInTheQueueNotifiesItsAuthorWithTheReasonAndTheRuleFromNoOne()
    {
        var item = Guid.CreateVersion7(_at);
        var post = Guid.CreateVersion7(_at.AddDays(-1));
        var comment = Guid.CreateVersion7(_at.AddHours(-1));
        var rejected = new Moderation.Contracts.ContentRejected(
            item, _postAuthor, "comment", post, comment, "Спам и обман", "4", _at);

        var draft = Assert.Single(NotificationRules.ForContentRejected(rejected));

        Assert.Equal((_postAuthor, NotificationType.ModerationContentRejected, Guid.Empty, (Guid?)post, (Guid?)comment),
            (draft.RecipientAccountId, draft.Type, draft.ActorAccountId, draft.PostId, draft.CommentId));
        Assert.Equal(("comment", "Спам и обман", "4"), (draft.Sanction, draft.Reason, draft.Rule));
        Assert.Null(draft.ReasonNote);
        var image = Assert.Single(NotificationRules.ForContentRejected(
            rejected with { ItemId = Guid.CreateVersion7(_at), ContentKind = "image", PostId = null, CommentId = null }));
        Assert.Equal(("image", (Guid?)null), (image.Sanction, image.PostId));
        Assert.NotEqual(draft.SourceKey, image.SourceKey);
    }

    // E15-21, ADR-0192.
    [Fact]
    public void ADecidedAppealTellsWhoAppealedTheFinalOutcomeFromModeration()
    {
        var appeal = Guid.CreateVersion7(_at);
        var post = Guid.CreateVersion7(_at.AddDays(-1));
        var decided = new Moderation.Contracts.AppealDecided(
            appeal, _postAuthor, "sanction", "unpublishing", post, Overturned: true, "Ошиблись, простите", _at);

        var draft = Assert.Single(NotificationRules.ForAppealDecided(decided));

        Assert.Equal((_postAuthor, NotificationType.ModerationAppealOverturned, Guid.Empty, (Guid?)post),
            (draft.RecipientAccountId, draft.Type, draft.ActorAccountId, draft.PostId));
        Assert.Equal(("unpublishing", "Ошиблись, простите", (string?)null), (draft.Sanction, draft.ReasonNote, draft.Reason));
        var upheld = Assert.Single(NotificationRules.ForAppealDecided(
            decided with { Subject = "ban", Kind = "general", PostId = null, Overturned = false, Answer = null }));
        Assert.Equal((NotificationType.ModerationAppealUpheld, "general", (Guid?)null),
            (upheld.Type, upheld.Sanction, upheld.PostId));
        // One appeal notifies once, whatever its outcome.
        Assert.Equal(draft.SourceKey, upheld.SourceKey);
    }

    // E10-08, ADR-0117.
    [Fact]
    public void RepostNotifiesTheOriginalsAuthorOncePerReposter()
    {
        var post = Guid.CreateVersion7(_at.AddDays(-3));
        var reposted = new PostReposted(Guid.CreateVersion7(_at), post, _postAuthor, _actor, _at);

        var draft = Assert.Single(NotificationRules.ForRepost(reposted));
        Assert.Equal((_postAuthor, NotificationType.Repost, _actor, post), (draft.RecipientAccountId, draft.Type,
            draft.ActorAccountId, draft.PostId));
        Assert.Equal(_at, draft.OccurredAt);

        // Another repost of the same post by the same person, after the first was deleted, is the same action.
        var again = new PostReposted(Guid.CreateVersion7(_at.AddHours(1)), post, _postAuthor, _actor, _at.AddHours(1));
        Assert.Equal(draft.SourceKey, Assert.Single(NotificationRules.ForRepost(again)).SourceKey);
        Assert.Empty(NotificationRules.ForRepost(reposted with { ReposterAccountId = _postAuthor }));
    }

    // E07-13, ADR-0232: a post and a person make one notification, however often the author invites them.
    [Fact]
    public void AnInvitationOfACoAuthorNotifiesThePersonOncePerPost()
    {
        var post = Guid.CreateVersion7(_at.AddDays(-3));
        var invited = new CoAuthorInvited(post, _postAuthor, _actor, _at);

        var draft = Assert.Single(NotificationRules.ForCoAuthorInvitation(invited));
        Assert.Equal((_actor, NotificationType.CoAuthorInvitation, _postAuthor, post), (draft.RecipientAccountId, draft.Type,
            draft.ActorAccountId, draft.PostId));
        Assert.Equal(
            draft.SourceKey,
            Assert.Single(NotificationRules.ForCoAuthorInvitation(invited with { OccurredAt = _at.AddDays(1) })).SourceKey);
        Assert.Empty(NotificationRules.ForCoAuthorInvitation(invited with { InvitedAccountId = _postAuthor }));
    }

    // E19-10, ADR-0243: a proposal of a channel's post tells its author, about the draft and the blog, once per draft.
    [Fact]
    public void AProposalOfAChannelPostNotifiesItsAuthorOncePerDraft()
    {
        var post = Guid.CreateVersion7(_at);
        var blog = Guid.CreateVersion7(_at.AddDays(-1));
        var proposed = new TelegramPostProposed(post, blog, _postAuthor, "-1001", new Uri("https://t.me/c/1/7"), _at);

        var draft = Assert.Single(NotificationRules.ForTelegramPostProposal(proposed));
        Assert.Equal(
            (_postAuthor, NotificationType.TelegramPostProposal, _postAuthor, post, blog),
            (draft.RecipientAccountId, draft.Type, draft.ActorAccountId, draft.PostId, draft.BlogId));
        Assert.Equal(
            draft.SourceKey,
            Assert.Single(NotificationRules.ForTelegramPostProposal(proposed with { OccurredAt = _at.AddDays(1) })).SourceKey);
        Assert.NotEqual(
            draft.SourceKey,
            Assert.Single(NotificationRules.ForTelegramPostProposal(proposed with { PostId = Guid.NewGuid() })).SourceKey);
    }

    // E16-14c, ADR-0260: who earned an achievement is told once, with its name at that moment, as if from themselves, so
    // that the row leads to their own blog.
    [Fact]
    public void AnAchievementNotifiesWhoEarnedItOnceWithItsName()
    {
        var awarded = new AchievementAwarded(_postAuthor, "first-post", "Первая статья", _at);

        var draft = Assert.Single(NotificationRules.ForAchievement(awarded));

        Assert.Equal(
            (_postAuthor, NotificationType.AchievementAwarded, _postAuthor, "Первая статья", _at),
            (draft.RecipientAccountId, draft.Type, draft.ActorAccountId, draft.Achievement, draft.OccurredAt));
        Assert.Null(draft.PostId);
        Assert.Equal(
            draft.SourceKey, Assert.Single(NotificationRules.ForAchievement(awarded with { Title = "Дебют" })).SourceKey);
        Assert.NotEqual(
            draft.SourceKey, Assert.Single(NotificationRules.ForAchievement(awarded with { Key = "posts-10" })).SourceKey);
    }

    // E09-13, ADR-0184: a thread the post's author deleted tells each author of its comments once, from the post's
    // author and about the post; the post's author is not told about their own comments.
    [Fact]
    public void ADeletedThreadNotifiesTheAuthorsOfItsCommentsOnce()
    {
        var comment = Guid.CreateVersion7(_at.AddMinutes(-5));
        var post = Guid.CreateVersion7(_at.AddDays(-4));
        var deleted = new CommentThreadDeleted(
            comment, post, _postAuthor, [_parentAuthor, _actor, _parentAuthor, _postAuthor], 5, _at);

        var drafts = NotificationRules.ForCommentThreadDeleted(deleted);

        Assert.Equal([_parentAuthor, _actor], drafts.Select(d => d.RecipientAccountId));
        Assert.All(drafts, d =>
        {
            Assert.Equal(NotificationType.CommentThreadDeleted, d.Type);
            Assert.Equal(_postAuthor, d.ActorAccountId);
            Assert.Equal(post, d.PostId);
            Assert.Null(d.CommentId);
            Assert.Equal($"comment-thread:{comment:N}", d.SourceKey);
        });
        Assert.Empty(NotificationRules.ForCommentThreadDeleted(deleted with { AuthorAccountIds = [] }));
        Assert.Equal("comment_thread_deleted", NotificationEndpoints.TypeName(NotificationType.CommentThreadDeleted));
    }

    // E15-12, ADR-0176: a merge tells the merged topic's owner where it went; a change of owner tells both owners; the
    // other actions and the administrator's own topic notify no one.
    [Fact]
    public void TheAdministrationsActionsOnATopicNotifyItsOwners()
    {
        var topic = Guid.CreateVersion7(_at.AddDays(-5));
        var into = Guid.CreateVersion7(_at.AddDays(-4));
        var merge = new TopicAdministered(topic, TopicAdminActions.Merge, _actor, _postAuthor, null, into, null, _at);
        var change = new TopicAdministered(topic, TopicAdminActions.ChangeOwner, _actor, _mentioned, _postAuthor, null, null, _at);

        var merged = Assert.Single(NotificationRules.ForTopicAdministered(merge));
        var changed = NotificationRules.ForTopicAdministered(change);

        Assert.Equal((_postAuthor, NotificationType.TopicMerged, Guid.Empty, into),
            (merged.RecipientAccountId, merged.Type, merged.ActorAccountId, merged.BlogId));
        Assert.Equal(
            [(_mentioned, NotificationType.TopicOwnerAssigned), (_postAuthor, NotificationType.TopicOwnerRemoved)],
            changed.Select(d => (d.RecipientAccountId, d.Type)));
        Assert.All(changed, d => Assert.Equal(topic, d.BlogId));
        Assert.Equal(merged.SourceKey, Assert.Single(NotificationRules.ForTopicAdministered(merge)).SourceKey);
        Assert.Empty(NotificationRules.ForTopicAdministered(merge with { Action = TopicAdminActions.Hide }));
        Assert.Empty(NotificationRules.ForTopicAdministered(merge with { Action = TopicAdminActions.Rename }));
        Assert.Empty(NotificationRules.ForTopicAdministered(merge with { OwnerAccountId = _actor }));
        Assert.Empty(NotificationRules.ForTopicAdministered(merge with { OwnerAccountId = null }));
    }

    // E11-12, ADR-0121: an offer of a topic notifies the person it is offered to, about the topic; once per offer.
    [Fact]
    public void AnOfferOfATopicNotifiesItsRecipientOncePerOffer()
    {
        var topic = Guid.CreateVersion7(_at.AddDays(-5));
        var offered = new TopicTransferOffered(topic, _postAuthor, _actor, _at);

        var draft = Assert.Single(NotificationRules.ForTopicTransfer(offered));

        Assert.Equal((_actor, NotificationType.TopicTransferOffer, _postAuthor, topic),
            (draft.RecipientAccountId, draft.Type, draft.ActorAccountId, draft.BlogId));
        Assert.Null(draft.PostId);
        Assert.Equal(draft.SourceKey, Assert.Single(NotificationRules.ForTopicTransfer(offered)).SourceKey);
        Assert.NotEqual(
            draft.SourceKey, Assert.Single(NotificationRules.ForTopicTransfer(offered with { OccurredAt = _at.AddDays(1) })).SourceKey);
        Assert.Empty(NotificationRules.ForTopicTransfer(offered with { ToAccountId = _postAuthor }));
    }

    // E11-04, ADR-0118: a new post notifies each subscriber who asked for it once, about the post; never its author.
    [Fact]
    public void ANewPostNotifiesTheSubscribersWithTheBellButNotItsAuthor()
    {
        var post = Guid.CreateVersion7(_at);
        var blog = Guid.CreateVersion7(_at.AddDays(-5));
        var published = new PostPublished(post, blog, _postAuthor, _at);

        var drafts = NotificationRules.ForNewPost(published, [_actor, _mentioned, _actor, _postAuthor]);

        Assert.Equal([_actor, _mentioned], drafts.Select(d => d.RecipientAccountId));
        Assert.All(drafts, d => Assert.Equal(
            (NotificationType.SubscriptionPost, _postAuthor, post, blog, _at, $"post:{post:N}"),
            (d.Type, d.ActorAccountId, d.PostId, d.BlogId, d.OccurredAt, d.SourceKey)));
        Assert.Empty(NotificationRules.ForNewPost(published, []));
    }

    // E05-21, ADR-0148: the owner of each personal blog a post mentions, once, never the author; a blog without an
    // owner among the personal ones (a topic, a blog that is gone) notifies no one.
    [Fact]
    public void MentionInAPostNotifiesTheOwnersOfTheBlogsOnceButNotTheAuthor()
    {
        var post = Guid.CreateVersion7(_at);
        var (blog, again, own, topic) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var mentioned = new PostMentioned(post, _postAuthor, [blog, again, own, topic], _at);
        var owners = new Dictionary<Guid, Guid> { [blog] = _mentioned, [again] = _mentioned, [own] = _postAuthor };

        var draft = Assert.Single(NotificationRules.ForPostMention(mentioned, owners));

        Assert.Equal(
            (_mentioned, NotificationType.PostMention, _postAuthor, post, blog, _at, $"post-mention:{post:N}"),
            (draft.RecipientAccountId, draft.Type, draft.ActorAccountId, draft.PostId, draft.BlogId, draft.OccurredAt,
                draft.SourceKey));
    }

    private static CommentPosted Comment(
        Guid? author = null,
        Guid? parentAuthor = null,
        IReadOnlyList<Guid>? mentioned = null) =>
        new(
            Guid.CreateVersion7(_at),
            Guid.CreateVersion7(_at.AddDays(-3)),
            _postAuthor,
            author ?? _actor,
            parentAuthor is null ? null : Guid.CreateVersion7(_at.AddMinutes(-5)),
            parentAuthor,
            mentioned ?? [],
            _at);
}
