using Platform.Modules.Posts.Contracts;
using Platform.Modules.Preferences.Contracts;

namespace Platform.Modules.Preferences;

/// <summary>The colour theme of the interface (FR-UI): the system's choice, light or dark.</summary>
public enum ThemeChoice
{
    System = 1,
    Light = 2,
    Dark = 3,
}

/// <summary>The font of the text of posts (E02-09, ADR-0230): a token of <c>brand/tokens.json</c>.</summary>
public enum ReadingFont
{
    Sans = 1,
    Serif = 2,
}

/// <summary>The size of the text of posts (E02-09, ADR-0230): a token <c>reading-…</c> of <c>brand/tokens.json</c>.</summary>
public enum ReadingSize
{
    Small = 1,
    Medium = 2,
    Large = 3,
    XLarge = 4,
}

/// <summary>The feed the home page opens (E08-13, ADR-0110).</summary>
public enum HomeFeed
{
    Popular = 1,
    Fresh = 2,
    My = 3,
}

/// <summary>
/// The settings of one person that follow them to every device (ADR-0070). An account with no row has the defaults
/// of <see cref="For"/>. A later section adds its columns here or keeps them
/// in the module that uses them, as its own ADR decides; the notifications' are in theirs (E12-05, ADR-0212).
/// </summary>
public sealed class AccountPreferences
{
    public Guid AccountId { get; init; }

    /// <summary>The theme of «Основные»; the left menu's switch changes the same choice.</summary>
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;

    /// <summary>The font of the text of posts (E02-09, ADR-0230); without serifs until the person picks another.</summary>
    public ReadingFont ReadingFont { get; set; } = ReadingFont.Sans;

    /// <summary>The size of the text of posts (E02-09, ADR-0230).</summary>
    public ReadingSize ReadingSize { get; set; } = ReadingSize.Medium;

    /// <summary>
    /// The rating filter of «Свежее» (E08-07, ADR-0106): the lowest rating shown, one of
    /// <see cref="Platform.Modules.Posts.Contracts.FreshFeedRating.Thresholds"/>, or <c>null</c> for every post.
    /// </summary>
    public int? FreshMinRating { get; set; }

    /// <summary>The feed the home page opens (E08-13, ADR-0110); «Популярное» until the person picks another.</summary>
    public HomeFeed HomeFeed { get; set; } = HomeFeed.Popular;

    /// <summary>Whether videos in a feed start playing without sound (E08-13, ADR-0110); on until turned off.</summary>
    public bool AutoplayVideo { get; set; } = true;

    /// <summary>
    /// Whether the posts the person opened are left out of the feeds (E08-10, ADR-0195); off until turned on.
    /// </summary>
    public bool HideViewed { get; set; }

    /// <summary>The order of «Моя лента» (E08-04a, ADR-0089); by date until the person picks the other.</summary>
    public MyFeedSort MyFeedSort { get; set; } = MyFeedSort.Date;

    /// <summary>
    /// Who may write to the person in private messages (E13-08, ADR-0204); everyone until the person narrows it.
    /// </summary>
    public IncomingMessages IncomingMessages { get; set; } = IncomingMessages.Everyone;

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>What an account has before it changes anything.</summary>
    public static AccountPreferences For(Guid accountId) =>
        accountId == Guid.Empty
            ? throw new ArgumentException("Settings belong to an account.", nameof(accountId))
            : new() { AccountId = accountId };
}

/// <summary>The rules of the settings, without a database.</summary>
public static class PreferenceRules
{
    /// <summary>The theme for its API name (case-insensitive), or <c>null</c> for anything else.</summary>
    public static ThemeChoice? ParseTheme(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "system" => ThemeChoice.System,
        "light" => ThemeChoice.Light,
        "dark" => ThemeChoice.Dark,
        _ => null,
    };

    /// <summary>The reading font for its API name (case-insensitive), or <c>null</c> for anything else.</summary>
    public static ReadingFont? ParseReadingFont(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "sans" => ReadingFont.Sans,
        "serif" => ReadingFont.Serif,
        _ => null,
    };

    /// <summary>The API name of a reading font.</summary>
    public static string NameOf(ReadingFont font) => font switch
    {
        ReadingFont.Serif => "serif",
        _ => "sans",
    };

    /// <summary>The reading size for its API name (case-insensitive), or <c>null</c> for anything else.</summary>
    public static ReadingSize? ParseReadingSize(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "small" => ReadingSize.Small,
        "medium" => ReadingSize.Medium,
        "large" => ReadingSize.Large,
        "xlarge" => ReadingSize.XLarge,
        _ => null,
    };

    /// <summary>The API name of a reading size.</summary>
    public static string NameOf(ReadingSize size) => size switch
    {
        ReadingSize.Small => "small",
        ReadingSize.Large => "large",
        ReadingSize.XLarge => "xlarge",
        _ => "medium",
    };

    /// <summary>The home feed for its API name (case-insensitive), or <c>null</c> for anything else.</summary>
    public static HomeFeed? ParseHomeFeed(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "popular" => HomeFeed.Popular,
        "fresh" => HomeFeed.Fresh,
        "my" => HomeFeed.My,
        _ => null,
    };

    /// <summary>The API name of a home feed.</summary>
    public static string NameOf(HomeFeed feed) => feed switch
    {
        HomeFeed.Fresh => "fresh",
        HomeFeed.My => "my",
        _ => "popular",
    };

    /// <summary>Who may write, for its API name (case-insensitive), or <c>null</c> for anything else.</summary>
    public static IncomingMessages? ParseIncomingMessages(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "everyone" => IncomingMessages.Everyone,
        "subscriptions" => IncomingMessages.Subscriptions,
        "nobody" => IncomingMessages.Nobody,
        _ => null,
    };

    /// <summary>The API name of who may write.</summary>
    public static string NameOf(IncomingMessages incoming) => incoming switch
    {
        IncomingMessages.Subscriptions => "subscriptions",
        IncomingMessages.Nobody => "nobody",
        _ => "everyone",
    };

    /// <summary>The API name of a theme.</summary>
    public static string NameOf(ThemeChoice theme) => theme switch
    {
        ThemeChoice.Light => "light",
        ThemeChoice.Dark => "dark",
        _ => "system",
    };
}
