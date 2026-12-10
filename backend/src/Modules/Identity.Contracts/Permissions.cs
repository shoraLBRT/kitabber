namespace Platform.Modules.Identity.Contracts;

/// <summary>
/// A role of the permission matrix (spec §3, ADR-0168). The roles form a ladder: each one has every right of the roles
/// below it. <see cref="Roles.Guest"/> and <see cref="Roles.User"/> are given by signing in or not, the
/// <see cref="Roles.TopicModerator"/> is appointed per topic by its owner in the Blogs module (ADR-0121), and only the
/// platform roles <see cref="Roles.Assignable"/> are granted to an account and stored by Identity.
/// </summary>
/// <param name="Name">The name in the API, the token-free role list and the migrator's command.</param>
/// <param name="Rank">The place on the ladder: a higher rank has every right of a lower one.</param>
/// <param name="Title">The Russian name in the documentation and the admin panel.</param>
/// <param name="Assignable">Whether the role is granted to an account (Identity) rather than given otherwise.</param>
public sealed record RoleDefinition(string Name, int Rank, string Title, bool Assignable);

/// <summary>The roles of the platform, lowest first (spec §3).</summary>
public static class Roles
{
    public const string Guest = "guest";
    public const string User = "user";
    public const string TopicModerator = "topic_moderator";
    public const string Moderator = "moderator";
    public const string Editor = "editor";
    public const string Admin = "admin";

    public static IReadOnlyList<RoleDefinition> All { get; } =
    [
        new(Guest, 0, "Гость", Assignable: false),
        new(User, 1, "Пользователь", Assignable: false),
        new(TopicModerator, 2, "Модератор темы", Assignable: false),
        new(Moderator, 3, "Модератор платформы", Assignable: true),
        new(Editor, 4, "Редакция", Assignable: true),
        new(Admin, 5, "Администратор", Assignable: true),
    ];

    /// <summary>The roles an account is granted and Identity keeps: moderator, editor, admin.</summary>
    public static IReadOnlyList<string> Assignable { get; } = [.. All.Where(r => r.Assignable).Select(r => r.Name)];

    public static bool IsAssignable(string? role) => role is not null && Assignable.Contains(role, StringComparer.Ordinal);

    /// <summary>The rank of <paramref name="role"/>; -1 for an unknown name.</summary>
    public static int RankOf(string role) => All.FirstOrDefault(r => r.Name == role)?.Rank ?? -1;
}

/// <summary>
/// A right of the matrix: the lowest role that has it. A topic-scoped right is a topic moderator's in their own topic
/// only (the Blogs module checks the topic); a platform moderator and above have it in every topic.
/// </summary>
/// <param name="Name">The name; the policy is <see cref="Permissions.Policy"/> of it.</param>
/// <param name="MinimumRole">The lowest role of <see cref="Roles"/> with the right.</param>
/// <param name="Description">What the right allows, in Russian, for the documentation.</param>
/// <param name="TopicScoped">Whether a topic moderator has it in their topic only.</param>
public sealed record PermissionDefinition(string Name, string MinimumRole, string Description, bool TopicScoped = false);

/// <summary>
/// The permission matrix (spec §3, ADR-0168): the single source of who may do what. docs/PERMISSIONS.md is generated
/// from it and a test keeps the two equal. An endpoint requires a right by its policy name:
/// <c>.RequireAuthorization(Permissions.Policy(Permissions.ReportsHandle))</c>. The policy reads the account's roles from
/// the database on every request, so a revoked role stops working at once, not when the access token expires.
/// </summary>
public static class Permissions
{
    /// <summary>The prefix of the policy names of the rights.</summary>
    public const string PolicyPrefix = "permission:";

    public const string ContentRead = "content.read";
    public const string ContentWrite = "content.write";
    public const string ReactionsSet = "reactions.set";
    public const string SubscriptionsManage = "subscriptions.manage";
    public const string BookmarksManage = "bookmarks.manage";
    public const string MessagesWrite = "messages.write";
    public const string ReportsCreate = "reports.create";
    public const string PreferencesManage = "preferences.manage";

    public const string TopicPostsRemove = "topic.posts.remove";
    public const string TopicPostsPin = "topic.posts.pin";
    public const string TopicCommentsDelete = "topic.comments.delete";

    public const string ReportsHandle = "reports.handle";
    public const string AccountsBan = "accounts.ban";
    public const string MessagesBan = "messages.ban";
    public const string PostsUnpublish = "posts.unpublish";
    public const string PostsDelete = "posts.delete";
    public const string FeedsExclude = "feeds.exclude";
    public const string PostsWarn = "posts.warn";
    public const string ReviewQueue = "review.queue";
    public const string AccountsView = "accounts.view";

    public const string EditorialPublish = "editorial.publish";
    public const string HomePin = "home.pin";

    public const string RolesManage = "roles.manage";
    public const string AuditRead = "audit.read";
    public const string PostsPurge = "posts.purge";
    public const string PostsLegalBlock = "posts.legal.block";
    public const string TopicsManage = "topics.manage";
    public const string DictionariesManage = "dictionaries.manage";
    public const string AchievementsManage = "achievements.manage";
    public const string SettingsManage = "settings.manage";
    public const string AntispamManage = "antispam.manage";
    public const string AccountsPrivateView = "accounts.private.view";
    public const string MetricsView = "metrics.view";
    public const string BlogsVerify = "blogs.verify";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(ContentRead, Roles.Guest, "Читать ленты, посты, комментарии, блоги и темы; искать; делиться ссылкой"),
        new(ContentWrite, Roles.User, "Писать посты и комментарии"),
        new(ReactionsSet, Roles.User, "Ставить реакции"),
        new(SubscriptionsManage, Roles.User, "Подписываться на блоги и темы"),
        new(BookmarksManage, Roles.User, "Вести закладки и чёрный список"),
        new(MessagesWrite, Roles.User, "Писать в мессенджер"),
        new(ReportsCreate, Roles.User, "Жаловаться"),
        new(PreferencesManage, Roles.User, "Настраивать ленты и уведомления"),
        new(TopicPostsRemove, Roles.TopicModerator, "Убирать пост из темы", TopicScoped: true),
        new(TopicPostsPin, Roles.TopicModerator, "Закреплять пост в теме", TopicScoped: true),
        new(TopicCommentsDelete, Roles.TopicModerator, "Удалять комментарии и ветки в постах темы", TopicScoped: true),
        new(ReportsHandle, Roles.Moderator, "Разбирать жалобы и обжалования"),
        new(AccountsBan, Roles.Moderator, "Банить на срок и навсегда: аккаунт только читает"),
        new(MessagesBan, Roles.Moderator, "Запрещать писать в мессенджер"),
        new(PostsUnpublish, Roles.Moderator, "Снимать посты с публикации"),
        new(PostsDelete, Roles.Moderator, "Удалять посты с возможностью вернуть"),
        new(FeedsExclude, Roles.Moderator, "Убирать посты из лент"),
        new(PostsWarn, Roles.Moderator, "Ставить предупреждение от модерации"),
        new(ReviewQueue, Roles.Moderator, "Работать с очередью проверки контента"),
        new(AccountsView, Roles.Moderator, "Искать пользователей и открывать их карточку: профиль, роли, баны, история санкций"),
        new(EditorialPublish, Roles.Editor, "Публиковать «материалы редакции» и новости (попадают в виджет новостей)"),
        new(HomePin, Roles.Editor, "Закреплять посты на главной"),
        new(RolesManage, Roles.Admin, "Управлять ролями"),
        new(AuditRead, Roles.Admin, "Читать журнал назначения ролей и действий модераторов"),
        new(PostsPurge, Roles.Admin, "Удалять посты окончательно, без возврата"),
        new(PostsLegalBlock, Roles.Admin, "Скрывать посты по требованию закона: с основанием, оно пишется в журнал"),
        new(TopicsManage, Roles.Admin, "Управлять темами"),
        new(DictionariesManage, Roles.Admin, "Управлять справочниками"),
        new(AchievementsManage, Roles.Admin, "Управлять ачивками"),
        new(SettingsManage, Roles.Admin, "Управлять настройками платформы"),
        new(AntispamManage, Roles.Admin, "Вести списки антиспама: стоп-слова, спам-домены, сокращатели ссылок"),
        new(AccountsPrivateView, Roles.Admin,
            "Смотреть персональные данные пользователя по необходимости: с причиной, каждый просмотр пишется в журнал"),
        new(MetricsView, Roles.Admin,
            "Смотреть сводку метрик платформы: регистрации, посты, нагрузку и время реакции модерации"),
        new(BlogsVerify, Roles.Admin,
            "Ставить и снимать бесплатную отметку подлинности блога: каждое действие пишется в журнал"),
    ];

    /// <summary>The policy that requires <paramref name="permission"/>.</summary>
    public static string Policy(string permission) => PolicyPrefix + permission;

    /// <summary>Whether <paramref name="role"/> has <paramref name="permission"/> (in its own topic, if topic-scoped).</summary>
    public static bool Allows(string role, string permission)
    {
        var definition = All.FirstOrDefault(p => p.Name == permission)
            ?? throw new ArgumentException($"Unknown permission '{permission}'.", nameof(permission));
        var rank = Roles.RankOf(role);
        return rank >= 0 && rank >= Roles.RankOf(definition.MinimumRole);
    }

    /// <summary>
    /// Whether an account of <paramref name="rank"/> has <paramref name="permission"/> everywhere: a topic-scoped right
    /// needs a platform moderator, since a topic moderator has it only where the Blogs module says so.
    /// </summary>
    public static bool AllowsEverywhere(int rank, PermissionDefinition permission)
    {
        ArgumentNullException.ThrowIfNull(permission);
        var needed = permission.TopicScoped ? Roles.RankOf(Roles.Moderator) : Roles.RankOf(permission.MinimumRole);
        return rank >= needed;
    }

    /// <summary>The rights of <paramref name="role"/>, in the order of the matrix.</summary>
    public static IReadOnlyList<string> Of(string role) => [.. All.Where(p => Allows(role, p.Name)).Select(p => p.Name)];
}
