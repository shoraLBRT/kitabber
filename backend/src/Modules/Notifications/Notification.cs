namespace Platform.Modules.Notifications;

/// <summary>
/// What a notification tells about (FR-NOTIFY, ADR-0092). The set grows with the events of the spec — a new post in a
/// subscription, a repost, a post-reply, an achievement, a moderator's decision — each one a new value and a new rule
/// in <see cref="NotificationRules"/>; the stored name is the value's name, so a value is never renamed.
/// </summary>
public enum NotificationType
{
    /// <summary>Someone replied to the recipient's comment.</summary>
    CommentReply = 1,

    /// <summary>Someone commented on the recipient's post (not as a reply to the recipient's own comment).</summary>
    PostComment = 2,

    /// <summary>Someone put a reaction on the recipient's post or comment.</summary>
    Reaction = 3,

    /// <summary>Someone mentioned the recipient's personal blog in a comment (E09-11, ADR-0165).</summary>
    Mention = 4,

    /// <summary>Someone subscribed to the recipient's personal blog.</summary>
    NewSubscriber = 5,

    /// <summary>Someone reposted the recipient's post into their blog (E10-08, ADR-0117).</summary>
    Repost = 6,

    /// <summary>A blog or a topic the recipient turned notifications on for got a new post (E11-04, ADR-0118).</summary>
    SubscriptionPost = 7,

    /// <summary>The owner of a topic offered it to the recipient, who accepts or declines (E11-12, ADR-0121).</summary>
    TopicTransferOffer = 8,

    /// <summary>Someone mentioned the recipient's personal blog in a post (E05-21, ADR-0148).</summary>
    PostMention = 9,

    /// <summary>Someone published a post in reply to the recipient's post (E07-10, ADR-0163).</summary>
    PostReply = 10,

    /// <summary>
    /// A moderator put a sanction on the recipient's post (E15-04, ADR-0169), with its kind and reason; no actor is
    /// named — the row is from «Модерация».
    /// </summary>
    ModerationSanction = 11,

    /// <summary>A moderator lifted a sanction of the recipient's post (E15-04, ADR-0169).</summary>
    ModerationSanctionLifted = 12,

    /// <summary>
    /// A moderator banned the recipient (E15-05, ADR-0171): the kind in <see cref="Notification.Sanction"/>, the term in
    /// <see cref="Notification.Until"/> and the reason; no actor is named.
    /// </summary>
    AccountRestricted = 13,

    /// <summary>A moderator lifted a ban of the recipient before its term (E15-05, ADR-0171).</summary>
    AccountRestrictionLifted = 14,

    /// <summary>
    /// The administration merged the recipient's topic into another (E15-12, ADR-0176); the blog is the topic that took
    /// it. No actor is named.
    /// </summary>
    TopicMerged = 15,

    /// <summary>The administration made the recipient the owner of the topic (E15-12, ADR-0176); no actor is named.</summary>
    TopicOwnerAssigned = 16,

    /// <summary>The administration gave the recipient's topic to another owner (E15-12, ADR-0176); no actor is named.</summary>
    TopicOwnerRemoved = 17,

    /// <summary>
    /// The post's author deleted a thread under their post with the recipient's comment in it (E09-13, ADR-0184); the
    /// actor is the post's author, the post is named, the deleted comment is not.
    /// </summary>
    CommentThreadDeleted = 18,

    /// <summary>
    /// A moderator took the recipient's comment or image off in the review queue (E15-16, ADR-0190): the content kind in
    /// <see cref="Notification.Sanction"/>, the reason and the point of the rules; no actor is named.
    /// </summary>
    ModerationContentRejected = 19,

    /// <summary>
    /// Another moderator upheld the decision the recipient appealed (E15-21, ADR-0192): the kind of the sanction or the
    /// ban in <see cref="Notification.Sanction"/>, the moderator's answer in <see cref="Notification.ReasonNote"/>; no
    /// actor is named. The outcome is final.
    /// </summary>
    ModerationAppealUpheld = 20,

    /// <summary>
    /// Another moderator overturned the decision the recipient appealed and lifted it (E15-21, ADR-0192); as
    /// <see cref="ModerationAppealUpheld"/> otherwise.
    /// </summary>
    ModerationAppealOverturned = 21,

    /// <summary>
    /// The author of a post invited the recipient to be its co-author (E07-13, ADR-0232), who accepts or declines on the
    /// post's page.
    /// </summary>
    CoAuthorInvitation = 22,

    /// <summary>
    /// A new post of the recipient's linked Telegram channel waits as their draft (E19-10, ADR-0243): «Опубликовать»,
    /// «Править» or «Пропустить». The actor is the recipient; the row is from «Telegram». The notification goes when the
    /// proposal is answered.
    /// </summary>
    TelegramPostProposal = 23,

    /// <summary>
    /// A post of the recipient's channel was edited in Telegram after they had edited it on the platform (E19-11,
    /// ADR-0254): the edit waits for them to apply or dismiss it. From «Telegram»; goes when the offer ends.
    /// </summary>
    TelegramPostEdit = 24,

    /// <summary>
    /// The recipient earned an achievement (E16-14c, ADR-0260), named in <see cref="Notification.Achievement"/>. The actor
    /// is the recipient: the row leads to their own blog, where the achievements are.
    /// </summary>
    AchievementAwarded = 25,
}

/// <summary>
/// A notification of one person about one action of another (FR-NOTIFY, ADR-0092). The recipient and the actor are
/// known only by their account_id (FR-ID-1); what the action was about — a post, a comment, a blog — only by its
/// identifier, read again from its module when the notification is shown (E12-02). <see cref="SourceKey"/> names the
/// action, so that one action never notifies the same person twice.
/// </summary>
public sealed class Notification
{
    public Guid Id { get; init; }

    /// <summary>Who is notified.</summary>
    public Guid RecipientAccountId { get; init; }

    public NotificationType Type { get; init; }

    /// <summary>Who acted: the author of the comment, the person who reacted or subscribed.</summary>
    public Guid ActorAccountId { get; init; }

    /// <summary>The post the action is about or under; <c>null</c> for a subscription.</summary>
    public Guid? PostId { get; init; }

    /// <summary>The comment the action is or is about; <c>null</c> when it is about a post or a blog.</summary>
    public Guid? CommentId { get; init; }

    /// <summary>The blog subscribed to, or the blog of a new post in a subscription; <c>null</c> for the other types.</summary>
    public Guid? BlogId { get; init; }

    /// <summary>The reaction, as the client names it (<c>like</c>); <c>null</c> for the other types.</summary>
    public string? ReactionKind { get; init; }

    /// <summary>
    /// The sanction of a moderation notification (E15-04, ADR-0169): one of the kinds of the Moderation module;
    /// <c>null</c> for the other types.
    /// </summary>
    public string? Sanction { get; init; }

    /// <summary>The name of the reason of a sanction put; <c>null</c> for the other types and a sanction lifted.</summary>
    public string? Reason { get; init; }

    /// <summary>The moderator's words to the author; <c>null</c> without any.</summary>
    public string? ReasonNote { get; init; }

    /// <summary>
    /// The point of the rules the reason stands on (E15-16, ADR-0190); <c>null</c> for «Другое», for a notification
    /// written before it and for the other types.
    /// </summary>
    public string? Rule { get; init; }

    /// <summary>
    /// The name of the achievement earned, as it was when it was given (E16-14c, ADR-0260): a later rename of the rule does
    /// not rewrite it. <c>null</c> for the other types.
    /// </summary>
    public string? Achievement { get; init; }

    /// <summary>The term of a ban (E15-05, ADR-0171); <c>null</c> for a ban for good and the other types.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>The action, the same for every repeat of its event (<see cref="NotificationRules"/>).</summary>
    public string SourceKey { get; init; } = string.Empty;

    /// <summary>When the action happened.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the recipient read it (E12-02, E12-03); <c>null</c> while unread.</summary>
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>
    /// Whether it is shown on the site (E12-05, ADR-0212): the feed, the counter and the marks see only these. A
    /// notification the person turned off on the site but takes in another channel is kept with <c>false</c>, for that
    /// channel to read.
    /// </summary>
    public bool OnSite { get; init; } = true;

    /// <summary>
    /// The row of the feed the notification is shown in (E12-03, ADR-0122): the same for the reactions to one post or
    /// comment, the reposts of one post, the comments under one post and the new subscribers of one blog; the
    /// notification's own id for the other types. The database computes it from the other columns
    /// (<see cref="NotificationsDbContext.GroupKeySql"/>), so nothing writes it.
    /// </summary>
    public string GroupKey { get; private set; } = string.Empty;
}
