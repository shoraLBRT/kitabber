namespace Platform.Modules.Pages;

/// <summary>A static page the site has: its address and what it shows until an administrator saves its text.</summary>
/// <param name="Slug">The address on the site, <c>/&lt;slug&gt;</c>, and the key in the API.</param>
/// <param name="Title">The title of the placeholder.</param>
/// <param name="Placeholder">The text of the placeholder: it says the text is still to come and promises nothing.</param>
public sealed record StaticPageDefinition(string Slug, string Title, string Placeholder);

/// <summary>
/// The static pages of the site (E15-15, FR-MOD, ADR-0178). The set is fixed in code, like the site's routes; only their
/// texts are edited. The texts themselves are the owner's (#158, docs/content-policy.md): until one is saved, a page
/// shows a placeholder that says so and nothing else — no rule and no legal promise is made up here.
/// </summary>
public static class StaticPageCatalog
{
    public const string About = "about";
    public const string Rules = "rules";
    public const string Privacy = "privacy";
    public const string Recommendations = "recommendations";

    private const string _pending =
        "Текст этой страницы ещё готовится. Администрация опубликует его здесь, как только он будет готов.";

    public static IReadOnlyList<StaticPageDefinition> All { get; } =
    [
        new(About, "О проекте", _pending),
        new(Rules, "Правила", _pending),
        new(Privacy, "Политика конфиденциальности", _pending),
        new(Recommendations, "Правила рекомендаций", _pending),
    ];

    /// <summary>The page at <paramref name="slug"/>, or <c>null</c> when the site has none.</summary>
    public static StaticPageDefinition? Find(string? slug) =>
        All.FirstOrDefault(p => string.Equals(p.Slug, slug, StringComparison.Ordinal));
}
