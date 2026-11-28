namespace Platform.Modules.FeatureFlags;

/// <summary>One flag the platform knows (ADR-0125).</summary>
/// <param name="Name">The name the API and the clients use, in camelCase.</param>
/// <param name="Default">The value while nobody has changed it.</param>
/// <param name="Description">What it turns on, for the operator's list.</param>
public sealed record FeatureFlagDefinition(string Name, bool Default, string Description);

/// <summary>
/// The flags of the platform (E01-14, ADR-0125): a flag exists only here, with its default, so a typo in a stored row
/// or in a command never turns into a new flag. A task that hides a feature behind a flag adds its line; the task
/// that finishes the feature removes the line and the checks of the clients.
/// </summary>
public static class FeatureFlagCatalog
{
    /// <summary>The «Редактировать» item of the post's menu (ADR-0053) until editing a published post is built.</summary>
    public const string PostEdit = "postEdit";

    /// <summary>The «Пожаловаться» item of the post's menu (ADR-0053) until reports are built (E15-02).</summary>
    public const string PostReport = "postReport";

    public static IReadOnlyList<FeatureFlagDefinition> All { get; } =
    [
        new(PostEdit, false, "«Редактировать» в меню поста"),
        new(PostReport, false, "«Пожаловаться» в меню поста"),
    ];

    /// <summary>The flag of that name, or null when the platform has no such flag.</summary>
    public static FeatureFlagDefinition? Find(string name) =>
        All.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
}
