using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;
using Platform.Http.RateLimiting;
using Platform.Modules.Media.LinkPreviews;

namespace Platform.Modules.Media.Gifs;

/// <summary>Who answers the GIF search (ADR-0162): Tenor over its API, or the fake of tests and local runs.</summary>
public enum GifProviderKind
{
    Tenor,
    Fake,
}

/// <summary>
/// The GIF search and favourites (E06-11, ADR-0162); each setting is described in docs/CONFIG.md. Without a key the
/// Tenor provider is off and the API says so (<see cref="Enabled"/>); the fake is always on.
/// </summary>
/// <param name="Provider">Who answers the search.</param>
/// <param name="ApiKey">The key of the provider's API; empty turns the feature off.</param>
/// <param name="PageSize">How many GIFs one page of the search holds.</param>
/// <param name="Timeout">The longest call of the provider: a search, a preview or the download of a picked GIF.</param>
/// <param name="MaxPreviewBytes">The most bytes of one preview the API passes on.</param>
/// <param name="MaxFavourites">The most favourite GIFs an account keeps.</param>
public sealed record GifSettings(
    GifProviderKind Provider, string? ApiKey, int PageSize, TimeSpan Timeout, int MaxPreviewBytes, int MaxFavourites)
{
    public const string ProviderKey = "Media:Gifs:Provider";
    public const string ApiKeyKey = "Media:Gifs:ApiKey";
    public const string PageSizeKey = "Media:Gifs:PageSize";
    public const string TimeoutSecondsKey = "Media:Gifs:TimeoutSeconds";
    public const string MaxPreviewBytesKey = "Media:Gifs:MaxPreviewBytes";
    public const string MaxFavouritesKey = "Media:Gifs:MaxFavourites";

    /// <summary>The rate limit of <c>GET /api/v1/gifs/search</c>: per account.</summary>
    public const string SearchPolicy = "media.gif-search";

    /// <summary>The rate limit of <c>GET /api/v1/gifs/preview</c>: per address, the browser asks without a token.</summary>
    public const string PreviewPolicy = "media.gif-preview";

    public const int DefaultPageSize = 24;
    public const int MaxPageSize = 50;
    public const int DefaultTimeoutSeconds = 5;
    public const int DefaultMaxPreviewBytes = 1024 * 1024;
    public const int DefaultMaxFavourites = 100;

    /// <summary>A signed reference of a GIF lives a day: the search and the favourites hand out fresh ones.</summary>
    public static TimeSpan RefLifetime { get; } = TimeSpan.FromDays(1);

    /// <summary>Thirty searches a minute per account: typing waits for a pause, a page more is a scroll.</summary>
    public static RateLimitPolicy SearchDefaults { get; } = new(30, TimeSpan.FromMinutes(1));

    /// <summary>Three hundred previews a minute per address: a page of results is two dozen.</summary>
    public static RateLimitPolicy PreviewDefaults { get; } = new(300, TimeSpan.FromMinutes(1), RateLimitPartition.Ip);

    /// <summary>The feature is on with the fake, or with Tenor and its key.</summary>
    public bool Enabled => Provider == GifProviderKind.Fake || !string.IsNullOrWhiteSpace(ApiKey);

    public static IReadOnlyList<Setting> All { get; } =
    [
        new(ProviderKey, "who answers the GIF search: Tenor (its API v2, strict content filter), or Fake for tests and local runs")
        {
            Default = nameof(GifProviderKind.Tenor),
            AllowedValues = Enum.GetNames<GifProviderKind>(),
        },
        new(ApiKeyKey, "key of the Tenor API; without it the GIF search and favourites are off") { Secret = true },
        new(PageSizeKey, $"GIFs on one page of the search, 1 to {MaxPageSize}")
        {
            Default = DefaultPageSize.ToString(CultureInfo.InvariantCulture),
        },
        new(TimeoutSecondsKey, "longest call of the GIF provider in seconds: a search, a preview or a download")
        {
            Default = DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(MaxPreviewBytesKey, "most bytes of one GIF preview passed on to the browser")
        {
            Default = DefaultMaxPreviewBytes.ToString(CultureInfo.InvariantCulture),
        },
        new(MaxFavouritesKey, "most favourite GIFs one account keeps")
        {
            Default = DefaultMaxFavourites.ToString(CultureInfo.InvariantCulture),
        },
        .. RateLimitingSettings.Policy(SearchPolicy, SearchDefaults, "GIF searches"),
        .. RateLimitingSettings.Policy(PreviewPolicy, PreviewDefaults, "GIF previews"),
    ];

    /// <summary>The settings; a number that is not a positive whole number, or a page over the most, stops the host.</summary>
    public static GifSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var provider = Enum.TryParse<GifProviderKind>(configuration[ProviderKey], ignoreCase: true, out var kind)
            ? kind
            : GifProviderKind.Tenor;
        var pageSize = LinkPreviewSettings.ReadPositive(configuration, PageSizeKey, DefaultPageSize);
        if (pageSize > MaxPageSize)
        {
            throw new InvalidOperationException($"{PageSizeKey}: {pageSize} is more than {MaxPageSize}.");
        }

        return new GifSettings(
            provider,
            configuration[ApiKeyKey] is { Length: > 0 } key ? key.Trim() : null,
            pageSize,
            TimeSpan.FromSeconds(LinkPreviewSettings.ReadPositive(configuration, TimeoutSecondsKey, DefaultTimeoutSeconds)),
            LinkPreviewSettings.ReadPositive(configuration, MaxPreviewBytesKey, DefaultMaxPreviewBytes),
            LinkPreviewSettings.ReadPositive(configuration, MaxFavouritesKey, DefaultMaxFavourites));
    }
}
