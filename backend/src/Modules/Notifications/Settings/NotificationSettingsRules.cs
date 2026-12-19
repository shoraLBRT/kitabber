namespace Platform.Modules.Notifications.Settings;

/// <summary>How a notification reaches the person (FR-NOTIFY, ADR-0212); the stored name is the value's name.</summary>
public enum NotificationChannel
{
    /// <summary>The feed of the site, its counter and the realtime event.</summary>
    Site = 1,

    /// <summary>The browsers the person turned push on in (E12-06, ADR-0200).</summary>
    Push = 2,

    /// <summary>The mails of what was not read on the site, and the digest (E12-07, ADR-0213).</summary>
    Mail = 3,
}

/// <summary>
/// A row of the settings (E12-05, ADR-0212): what a person sees as one kind of event, one or several
/// <see cref="NotificationType"/>. The stored name is the value's name, so a value is never renamed.
/// </summary>
public enum NotificationEvent
{
    CommentReplies = 1,
    PostComments = 2,
    PostReplies = 3,
    Mentions = 4,
    SubscriptionPosts = 5,
    Reactions = 6,
    Reposts = 7,
    Subscribers = 8,
    Topics = 9,
    Moderation = 10,

    /// <summary>The weekly digest (E12-07, ADR-0213): no notification, so it has only the mail.</summary>
    Digest = 11,

    /// <summary>The invitations to be the co-author of a post (E07-13, ADR-0232).</summary>
    CoAuthors = 12,

    /// <summary>The proposals to carry a new post of the person's Telegram channel over (E19-10, ADR-0243).</summary>
    Telegram = 13,

    /// <summary>The achievements the person earned (E16-14c, ADR-0260).</summary>
    Achievements = 14,
}

/// <summary>
/// The matrix «событие × канал» (E12-05, FR-NOTIFY, ADR-0212): which row a type belongs to, what is on until the person
/// chooses and what cannot be turned off. Only the person's own choices are stored, so a row added later has its default
/// for everyone at once.
/// </summary>
public static class NotificationSettingsRules
{
    /// <summary>The rows in the order the screen shows them.</summary>
    public static IReadOnlyList<NotificationEvent> Events { get; } =
    [
        .. Enum.GetValues<NotificationEvent>()
            .OrderBy(e => e == NotificationEvent.CoAuthors ? (int)NotificationEvent.Mentions : (int)e)
            .ThenBy(e => (int)e),
    ];

    /// <summary>The row of a type. Every type has one: a new type without a branch here fails its test.</summary>
    public static NotificationEvent EventOf(NotificationType type) => type switch
    {
        NotificationType.CommentReply => NotificationEvent.CommentReplies,
        NotificationType.PostComment => NotificationEvent.PostComments,
        NotificationType.PostReply => NotificationEvent.PostReplies,
        NotificationType.Mention or NotificationType.PostMention => NotificationEvent.Mentions,
        NotificationType.CoAuthorInvitation => NotificationEvent.CoAuthors,
        NotificationType.TelegramPostProposal or NotificationType.TelegramPostEdit => NotificationEvent.Telegram,
        NotificationType.AchievementAwarded => NotificationEvent.Achievements,
        NotificationType.SubscriptionPost => NotificationEvent.SubscriptionPosts,
        NotificationType.Reaction => NotificationEvent.Reactions,
        NotificationType.Repost => NotificationEvent.Reposts,
        NotificationType.NewSubscriber => NotificationEvent.Subscribers,
        NotificationType.TopicTransferOffer
            or NotificationType.TopicMerged
            or NotificationType.TopicOwnerAssigned
            or NotificationType.TopicOwnerRemoved => NotificationEvent.Topics,
        NotificationType.ModerationSanction
            or NotificationType.ModerationSanctionLifted
            or NotificationType.AccountRestricted
            or NotificationType.AccountRestrictionLifted
            or NotificationType.CommentThreadDeleted
            or NotificationType.ModerationContentRejected
            or NotificationType.ModerationAppealUpheld
            or NotificationType.ModerationAppealOverturned => NotificationEvent.Moderation,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "The type has no row in the settings."),
    };

    /// <summary>The channels a row has: the digest comes only by mail.</summary>
    public static bool Has(NotificationEvent row, NotificationChannel channel) =>
        row != NotificationEvent.Digest || channel == NotificationChannel.Mail;

    /// <summary>
    /// What cannot be turned off: on the site, the decisions about the person's own content, account and topics — they
    /// have a right to know of them, and an offer of a topic, of a co-authorship or of a post of their channel waits for
    /// their answer.
    /// </summary>
    public static bool IsRequired(NotificationEvent row, NotificationChannel channel) =>
        channel == NotificationChannel.Site && row is (NotificationEvent.Moderation or NotificationEvent.Topics or NotificationEvent.CoAuthors
            or NotificationEvent.Telegram);

    /// <summary>
    /// What is on until the person chooses: everything on the site; push for what is addressed to them or asked for with
    /// the bell, not for the frequent reactions, reposts and subscribers nor for
    /// an achievement, which waits for nothing from them; mail only for what they would not want to miss
    /// while away. The digest is off: no one gets a selection they did not ask for.
    /// </summary>
    public static bool Default(NotificationEvent row, NotificationChannel channel) => channel switch
    {
        _ when !Has(row, channel) => false,
        NotificationChannel.Site => true,
        NotificationChannel.Push => row is not (
            NotificationEvent.Reactions or NotificationEvent.Reposts or NotificationEvent.Subscribers
            or NotificationEvent.Achievements),
        NotificationChannel.Mail => row is NotificationEvent.CommentReplies
            or NotificationEvent.PostReplies
            or NotificationEvent.Mentions
            or NotificationEvent.CoAuthors
            or NotificationEvent.Topics
            or NotificationEvent.Moderation,
        _ => false,
    };

    /// <summary>The name of a row in the API.</summary>
    public static string NameOf(NotificationEvent row) => row switch
    {
        NotificationEvent.CommentReplies => "comment_replies",
        NotificationEvent.PostComments => "post_comments",
        NotificationEvent.PostReplies => "post_replies",
        NotificationEvent.Mentions => "mentions",
        NotificationEvent.SubscriptionPosts => "subscription_posts",
        NotificationEvent.Reactions => "reactions",
        NotificationEvent.Reposts => "reposts",
        NotificationEvent.Subscribers => "subscribers",
        NotificationEvent.Topics => "topics",
        NotificationEvent.Moderation => "moderation",
        NotificationEvent.Digest => "digest",
        NotificationEvent.CoAuthors => "co_authors",
        NotificationEvent.Telegram => "telegram",
        NotificationEvent.Achievements => "achievements",
        _ => throw new ArgumentOutOfRangeException(nameof(row), row, "The row has no name."),
    };

    /// <summary>The name of a channel in the API.</summary>
    public static string NameOf(NotificationChannel channel) => channel switch
    {
        NotificationChannel.Site => "site",
        NotificationChannel.Push => "push",
        NotificationChannel.Mail => "mail",
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "The channel has no name."),
    };

    public static NotificationEvent? ParseEvent(string? name) =>
        Events.Where(e => NameOf(e) == name).Select(e => (NotificationEvent?)e).SingleOrDefault();

    public static NotificationChannel? ParseChannel(string? name) =>
        Enum.GetValues<NotificationChannel>().Where(c => NameOf(c) == name)
            .Select(c => (NotificationChannel?)c).SingleOrDefault();
}
