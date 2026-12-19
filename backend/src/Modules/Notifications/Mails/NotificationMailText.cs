using System.Globalization;
using Platform.Modules.Moderation.Contracts;

namespace Platform.Modules.Notifications.Mails;

/// <summary>What a row of the letter is made of, read again at the moment of sending.</summary>
/// <param name="Newest">The newest notification of the row.</param>
/// <param name="Actors">How many people the row stands for, 1 or more.</param>
/// <param name="ActorTitle">The name of the newest one's actor; <c>null</c> when they have none or the profile is gone.</param>
/// <param name="ActorBlogId">The actor's personal blog; <c>null</c> when there is none to open.</param>
/// <param name="PostTitle">The title of the post, when it is published and has one.</param>
/// <param name="PostShown">Whether the post is published.</param>
/// <param name="TopicTitle">The name of the topic of a topic notification, when it is shown.</param>
public sealed record MailRowSource(
    Notification Newest,
    int Actors,
    string? ActorTitle,
    Guid? ActorBlogId,
    string? PostTitle,
    bool PostShown,
    string? TopicTitle);

/// <summary>
/// The words and the links of the notification mails (E12-07, ADR-0213), the same as the site's feed has
/// (frontend/api/notifications.ts, <c>notifications.*</c> of the dictionary). A letter never carries the text of a comment
/// or a post nor the moderator's own words: they stay on the site, where they can be edited and deleted.
/// </summary>
public static class NotificationMailText
{
    /// <summary>The page of the settings every letter links to.</summary>
    public const string SettingsPath = "/settings/notifications";

    /// <summary>The page of the signed link that unsubscribes; the same address takes the one-click POST (ADR-0214).</summary>
    public const string UnsubscribePath = "/unsubscribe";

    public const string NotificationsPath = "/notifications";

    /// <summary>Titles longer than this are cut: the letter is a list of news, not their text.</summary>
    public const int TitleMaxLength = 120;

    private static readonly CultureInfo _culture = CultureInfo.GetCultureInfo("ru");

    /// <summary>The line of a row: «Аня и ещё 3 прокомментировали ваш пост: «Заголовок»».</summary>
    public static string Line(MailRowSource row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var n = row.Newest;
        var who = IsFromModeration(n.Type) ? "Модерация"
            : n.Type is NotificationType.TelegramPostProposal or NotificationType.TelegramPostEdit ? "Telegram"
            : n.Type == NotificationType.AchievementAwarded ? "Новая ачивка"
            : IsFromAdministration(n.Type) ? "Администрация"
            : OneLine(row.ActorTitle) ?? "Пользователь";
        var others = row.Actors > 1 ? $" и ещё {(row.Actors - 1).ToString(_culture)}" : string.Empty;
        var about = OneLine(row.PostTitle) ?? OneLine(row.TopicTitle);
        var line = $"{who}{others} {Action(n, row.Actors > 1)}{(about is null ? string.Empty : $": «{about}»")}";
        return n.Reason is null || !IsFromModeration(n.Type)
            ? line
            : $"{line}. Причина: {OneLine(n.Reason)}{(n.Rule is null ? string.Empty : $" (пункт {n.Rule} правил)")}";
    }

    /// <summary>Where a row leads on the site; what is no longer there to open leads to the feed of notifications.</summary>
    public static string Path(MailRowSource row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var n = row.Newest;
        if (n.Type == NotificationType.ModerationAppealUpheld)
        {
            return "/appeals";
        }

        // A proposal of a channel's post is a draft: the letter leads to the editor with it (ADR-0243).
        if (n.Type == NotificationType.TelegramPostProposal && n.PostId is { } draft)
        {
            return $"/write?draft={draft}";
        }

        if (n.Type is NotificationType.TopicTransferOffer or NotificationType.TopicOwnerAssigned && n.BlogId is { } topic)
        {
            return $"/topics/{topic}/manage";
        }

        if (IsFromAdministration(n.Type) && n.BlogId is { } other && row.TopicTitle is not null)
        {
            return $"/u/{other}";
        }

        if (n.PostId is { } post && row.PostShown)
        {
            // A comment a moderator took off has no place to lead to.
            return n.CommentId is { } comment
                && n.Type is not (NotificationType.ModerationContentRejected or NotificationType.ModerationSanction)
                ? $"/u/-/{post}#comment-{comment}"
                : $"/u/-/{post}";
        }

        // The achievements are in the recipient's own blog, and they are the actor (ADR-0260).
        return n.Type is NotificationType.NewSubscriber or NotificationType.AchievementAwarded && row.ActorBlogId is { } blog ? $"/u/{blog}" : NotificationsPath;
    }

    /// <summary>A name or a title as one line of at most <see cref="TitleMaxLength"/> characters; <c>null</c> for none.</summary>
    public static string? OneLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var parts = new StringInfo(line);
        return parts.LengthInTextElements <= TitleMaxLength
            ? line
            : parts.SubstringByTextElements(0, TitleMaxLength - 1).TrimEnd() + "…";
    }

    private static string Action(Notification n, bool several) => n.Type switch
    {
        NotificationType.CommentReply => "ответил на ваш комментарий",
        NotificationType.PostComment => several ? "прокомментировали ваш пост" : "прокомментировал ваш пост",
        NotificationType.Reaction => several ? "оценили вашу публикацию" : "оценил вашу публикацию",
        NotificationType.Mention => "упомянул вас в комментарии",
        NotificationType.NewSubscriber => several ? "подписались на ваш блог" : "подписался на ваш блог",
        NotificationType.Repost => several ? "сделали репост вашего поста" : "сделал репост вашего поста",
        NotificationType.SubscriptionPost => "опубликовал новый пост",
        NotificationType.TopicTransferOffer => "предлагает вам тему",
        NotificationType.PostMention => "упомянул вас в посте",
        NotificationType.CoAuthorInvitation => "приглашает вас в соавторы поста",
        NotificationType.TelegramPostProposal => "в вашем канале новый пост: опубликуйте, поправьте или пропустите его",
        NotificationType.TelegramPostEdit => "пост изменён в канале после вашей правки: примените правку или оставьте свой текст",
        NotificationType.AchievementAwarded => n.Achievement is null
            ? "появилась в вашем блоге"
            : $"«{OneLine(n.Achievement)}» появилась в вашем блоге",
        NotificationType.PostReply => "ответил постом на ваш пост",
        NotificationType.ModerationSanction => n.Sanction switch
        {
            SanctionKinds.FeedExclusion => "убрала ваш пост из лент",
            SanctionKinds.TopicRemoval => "убрала ваш пост из темы в ваш блог",
            SanctionKinds.Unpublishing => "сняла ваш пост с публикации",
            SanctionKinds.Deletion => "удалила ваш пост",
            SanctionKinds.Purge => "окончательно удалила ваш пост",
            SanctionKinds.LegalBlock => "скрыла ваш пост по требованию закона",
            SanctionKinds.CommentDeletion => "удалила ваш комментарий",
            SanctionKinds.CommentThreadHiding => "скрыла ваш комментарий вместе с ответами",
            _ => "изменила статус вашего поста",
        },
        NotificationType.ModerationSanctionLifted => n.Sanction switch
        {
            SanctionKinds.FeedExclusion => "вернула ваш пост в ленты",
            SanctionKinds.TopicRemoval => "вернула ваш пост в тему",
            SanctionKinds.Unpublishing => "вернула ваш пост в публикацию",
            SanctionKinds.Deletion => "восстановила ваш пост",
            SanctionKinds.LegalBlock => "вернула доступ к вашему посту",
            SanctionKinds.CommentDeletion => "вернула ваш комментарий",
            SanctionKinds.CommentThreadHiding => "вернула ваш комментарий вместе с ответами",
            _ => "изменила статус вашего поста",
        },
        NotificationType.AccountRestricted => n.Sanction == RestrictionKinds.Messages
            ? $"запретила вам писать сообщения {Term(n.Until)}"
            : $"ограничила ваш аккаунт {Term(n.Until)}: можно только читать",
        NotificationType.AccountRestrictionLifted => n.Sanction == RestrictionKinds.Messages
            ? "снова разрешила вам писать сообщения"
            : "сняла ограничение с вашего аккаунта",
        NotificationType.TopicMerged => "объединила вашу тему с другой, посты и подписчики теперь там",
        NotificationType.TopicOwnerAssigned => "передала вам тему",
        NotificationType.TopicOwnerRemoved => "передала вашу тему другому владельцу",
        NotificationType.CommentThreadDeleted => "удалил ветку с вашим комментарием под своим постом",
        NotificationType.ModerationContentRejected => n.Sanction switch
        {
            SpamContentKinds.Comment => "скрыла ваш комментарий",
            SpamContentKinds.Image => "удалила ваше изображение",
            _ => "изменила статус вашего поста",
        },
        NotificationType.ModerationAppealUpheld => "рассмотрела ваше обжалование и оставила решение в силе",
        NotificationType.ModerationAppealOverturned => "рассмотрела ваше обжалование и отменила решение",
        _ => throw new ArgumentOutOfRangeException(nameof(n), n.Type, "The type has no words for a mail."),
    };

    private static string Term(DateTimeOffset? until) => until is { } end
        ? "до " + end.UtcDateTime.ToString("d MMMM yyyy HH:mm '(UTC)'", _culture)
        : "навсегда";

    private static bool IsFromModeration(NotificationType type) => type
        is NotificationType.ModerationSanction
        or NotificationType.ModerationSanctionLifted
        or NotificationType.AccountRestricted
        or NotificationType.AccountRestrictionLifted
        or NotificationType.ModerationContentRejected
        or NotificationType.ModerationAppealUpheld
        or NotificationType.ModerationAppealOverturned;

    private static bool IsFromAdministration(NotificationType type) => type
        is NotificationType.TopicMerged
        or NotificationType.TopicOwnerAssigned
        or NotificationType.TopicOwnerRemoved;
}
