namespace Platform.Modules.Pages;

/// <summary>A static page the site has: its address and what it shows until an administrator saves its text.</summary>
/// <param name="Slug">The address on the site, <c>/&lt;slug&gt;</c>, and the key in the API.</param>
/// <param name="Title">The title until a text is saved.</param>
/// <param name="Text">The text until one is saved, in the format of a saved one (ADR-0178).</param>
/// <param name="Pending">
/// <paramref name="Text"/> only says that the text is still to come and promises nothing: the API gives it as a placeholder.
/// </param>
public sealed record StaticPageDefinition(string Slug, string Title, string Text, bool Pending);

/// <summary>
/// The static pages of the site (E15-15, FR-MOD, ADR-0178). The set is fixed in code, like the site's routes; only their
/// texts are edited. The texts are the owner's (#158, docs/content-policy.md): until one is saved, a page shows a
/// placeholder that says so and nothing else — no rule and no legal promise is made up here. The exception is
/// «Правила рекомендаций» (E14-06, ADR-0221): its text describes what the code does, so it comes with the code.
/// </summary>
public static class StaticPageCatalog
{
    public const string About = "about";
    public const string Rules = "rules";
    public const string Privacy = "privacy";
    public const string Recommendations = "recommendations";

    private const string _pending =
        "Текст этой страницы ещё готовится. Администрация опубликует его здесь, как только он будет готов.";

    // What RecommendedPostRules (ADR-0221), RecommendationRules (ADR-0211) and InterestingBlogs (ADR-0233) of the Posts module do,
    // in plain words.
    // PublishedRecommendationRulesTests compares the numbers with the code.
    private const string _recommendations = """
        Сайт сам выбирает посты в двух местах: в списке «Рекомендованные посты» раздела «Рейтинг» и в блоке «Читайте также» под постом. Ещё он предлагает блоги в блоке «Интересные блоги» справа от ленты. Здесь описано, как он это делает. Рекламы и платных мест в рекомендациях нет.

        ## Что учитывается

        - Ваши подписки на темы и блоги — в «Рекомендованных постах» и «Интересных блогах».
        - Посты, которые вы открывали, войдя в аккаунт. История хранится 180 дней с последнего открытия поста.
        - Посты и темы, которые вы скрыли, и чёрный список: ваш, а в «Интересных блогах» и авторов этих блогов.
        - Сами посты: тема, автор, хэштеги, дата публикации, реакции, комментарии и просмотры.

        Что читают другие люди вместе с этим постом, сайт не сравнивает. Вашу историю и подписки он использует для подбора только вам.

        ## Рекомендованные посты

        Пост получает баллы, если он опубликован за последние 30 дней:

        - 3 балла — вы подписаны на тему поста;
        - 3 балла — вы подписаны на автора;
        - 2 балла — вы недавно читали эту тему;
        - 2 балла — вы недавно читали этого автора;
        - 1 балл за каждый хэштег, который повторяется в постах, прочитанных вами недавно, но не больше 3 баллов.

        «Недавно читали» значит, что тема, автор или хэштег встретились хотя бы в 2 из последних 50 открытых вами чужих постов.

        Баллы складываются. Чем их больше, тем выше пост. При равных баллах выше более популярный: так же, как в ленте «Популярное», считаются реакции, комментарии, просмотры и свежесть. После постов с баллами идут популярные посты сайта.

        В списке не больше 20 постов, из них не больше 3 одного автора и не больше 5 из одной темы. Сравниваются не все посты: 100 самых популярных и по 100 самых новых из ваших подписок, из прочитанных тем и авторов и с прочитанными хэштегами.

        Если вы не вошли в аккаунт или пока ни на что не подписаны и ничего не читали, в списке только популярные посты.

        ## Читайте также

        Под постом стоят посты, близкие к нему:

        - 3 балла — та же тема;
        - 2 балла за каждый общий хэштег, считаются не больше 3 хэштегов;
        - 1 балл — тот же автор.

        При равных баллах выше более популярный пост. В блоке не больше 6 постов, из них не больше 3 одного автора. Сравниваются по 100 самых новых постов темы, автора и с общими хэштегами. Если близких постов меньше 3, блок дополняют популярные посты сайта, а если не хватает и их, блока нет.

        ## Интересные блоги

        Это первые 5 блогов из раздела «Рейтинг» за месяц. Рейтинг блога — сумма реакций на посты автора, опубликованные за последние 30 дней. Если вы вошли в аккаунт, здесь нет вашего блога, блогов, на которые вы подписаны, людей из вашего чёрного списка и тех, кто добавил в чёрный список вас: их места занимают следующие блоги рейтинга. Прочитанные посты на этот список не влияют.

        ## Чего в рекомендациях нет

        - Постов, которые вы уже открывали, войдя в аккаунт, и ваших собственных.
        - Скрытых вами постов и тем и авторов из вашего чёрного списка.
        - Постов, которые модерация убрала из лент или скрыла, и тем, скрытых администрацией.
        - Черновиков, снятых с публикации и удалённых постов и репостов.
        - В блоке «Читайте также» — ответов на этот пост и поста, на который он отвечает: они уже есть на странице.
        - Если вы не вошли в аккаунт — постов авторов, которые показывают их только вошедшим.

        О гостях сайт ради рекомендаций ничего не запоминает, поэтому гостю может встретиться уже прочитанный пост.

        ## Как изменить подборку

        - Подпишитесь на темы и блоги или отпишитесь от них.
        - Скройте пост или тему или добавьте автора в чёрный список.
        - Очистите историю на странице «Просмотренные»: подборка перестанет её учитывать, а открытые раньше посты смогут появиться снова.
        """;

    public static IReadOnlyList<StaticPageDefinition> All { get; } =
    [
        new(About, "О проекте", _pending, Pending: true),
        new(Rules, "Правила", _pending, Pending: true),
        new(Privacy, "Политика конфиденциальности", _pending, Pending: true),
        new(Recommendations, "Правила рекомендаций", StaticPageEndpoints.Normalize(_recommendations), Pending: false),
    ];

    /// <summary>The page at <paramref name="slug"/>, or <c>null</c> when the site has none.</summary>
    public static StaticPageDefinition? Find(string? slug) =>
        All.FirstOrDefault(p => string.Equals(p.Slug, slug, StringComparison.Ordinal));
}
