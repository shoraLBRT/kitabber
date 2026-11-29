using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;
using Platform.Http.RateLimiting;
using Platform.Modules.Media.LinkPreviews;

namespace Platform.Modules.Media.UrlImports;

/// <summary>
/// The upload of a picture by its link (E06-09, ADR-0143); described in docs/CONFIG.md. The addresses, ports and
/// redirects follow the rules of the link previews (<c>Media:LinkPreview:AllowedPorts</c>, ADR-0138); the size, the
/// limit of an image upload (<c>Media:MaxBytes:Image</c>).
/// </summary>
/// <param name="Timeout">The whole download of a picture, redirects included.</param>
public sealed record UrlImportSettings(TimeSpan Timeout)
{
    public const string TimeoutSecondsKey = "Media:FromUrl:TimeoutSeconds";

    /// <summary>The rate limit of <c>POST /api/v1/media/from-url</c>: per account.</summary>
    public const string Policy = "media.from-url";

    public const int DefaultTimeoutSeconds = 20;

    /// <summary>Ten pictures a minute per account: a download costs up to the image limit of memory and traffic.</summary>
    public static RateLimitPolicy PolicyDefaults { get; } = new(10, TimeSpan.FromMinutes(1));

    public static UrlImportSettings Default { get; } = new(TimeSpan.FromSeconds(DefaultTimeoutSeconds));

    public static IReadOnlyList<Setting> All { get; } =
    [
        new(TimeoutSecondsKey, "longest download of a picture by its link in seconds, redirects included")
        {
            Default = DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
        },
        .. RateLimitingSettings.Policy(Policy, PolicyDefaults, "uploads by link"),
    ];

    /// <summary>The settings; a timeout that is not a positive whole number stops the host.</summary>
    public static UrlImportSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new UrlImportSettings(TimeSpan.FromSeconds(
            LinkPreviewSettings.ReadPositive(configuration, TimeoutSecondsKey, DefaultTimeoutSeconds)));
    }
}
