using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;

namespace Platform.Modules.Notifications.Mails;

/// <summary>
/// The notification mails and the weekly digest (E12-07, ADR-0213). The address of the site is the switch too: a letter
/// without links to the site and to the settings is never sent.
/// </summary>
/// <param name="SiteUrl">The origin of the site, without a slash at the end; <c>null</c> when the mails are off.</param>
/// <param name="Interval">How often the workers look for letters to send; zero turns it off on this instance.</param>
public sealed record NotificationMailSettings(string? SiteUrl, TimeSpan Interval)
{
    public const string SiteUrlKey = "Notifications:Mail:SiteUrl";
    public const string IntervalKey = "Notifications:Mail:IntervalSeconds";
    public const int DefaultIntervalSeconds = 60;

    /// <summary>Whether the mails are on: they are written, and the settings show the column «Почта».</summary>
    public bool Enabled => SiteUrl is not null;

    /// <summary>The settings of the API host, which tells whether the mails are on and takes their unsubscribe links.</summary>
    public static IReadOnlyList<Setting> Api { get; } =
    [
        new(SiteUrlKey, "address of the site for the links of the notification mails, for example https://example.org; without it neither these mails nor the digest are sent"),
        .. UnsubscribeTokens.Settings,
    ];

    /// <summary>The settings of the workers, which send.</summary>
    public static IReadOnlyList<Setting> Workers { get; } =
    [
        .. Api,
        new(IntervalKey, "how often the workers look for notification mails and digests to send, in seconds; 0 turns it off on this instance")
        {
            Default = "60",
        },
    ];

    /// <summary>The settings as configured; a wrong value stops the host at the start.</summary>
    public static NotificationMailSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string? site = null;
        if (configuration[SiteUrlKey] is { Length: > 0 } address)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                || uri.PathAndQuery != "/" || uri.Fragment.Length > 0)
            {
                throw new InvalidOperationException(
                    $"{SiteUrlKey} = '{address}': expected the origin of the site, such as https://example.org.");
            }

            site = uri.GetLeftPart(UriPartial.Authority);
        }

        var seconds = DefaultIntervalSeconds;
        if (configuration[IntervalKey] is { Length: > 0 } interval
            && !int.TryParse(interval, NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
        {
            throw new InvalidOperationException($"{IntervalKey} = '{interval}': expected a number of seconds, 0 or more.");
        }

        return new NotificationMailSettings(site, TimeSpan.FromSeconds(seconds));
    }
}
