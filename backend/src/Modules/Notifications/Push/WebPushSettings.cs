using Microsoft.Extensions.Configuration;
using Platform.Configuration;

namespace Platform.Modules.Notifications.Push;

/// <summary>Who delivers browser push (E12-06, ADR-0200).</summary>
public enum WebPushProvider
{
    /// <summary>No push: the key is not given out, nothing is sent; the button «Включить push» is not shown.</summary>
    Off,

    /// <summary>The real push services of the browsers, signed with the owner's VAPID keys (RFC 8292).</summary>
    Vapid,

    /// <summary>The fake of tests and a developer's machine: it records what it would send (<see cref="FakeWebPushSender"/>).</summary>
    Fake,
}

/// <summary>
/// The delivery of browser push (E12-06, ADR-0200): the provider and, for <see cref="WebPushProvider.Vapid"/>, the
/// application server's key pair and the contact the push services see.
/// </summary>
/// <param name="Provider">Who delivers.</param>
/// <param name="PublicKey">The public VAPID key, base64url of the uncompressed P-256 point; the browser subscribes with it.</param>
/// <param name="PrivateKey">The private VAPID key, base64url of the P-256 scalar; <c>null</c> for the fake.</param>
/// <param name="Subject">A <c>mailto:</c> or <c>https:</c> contact of the operator for the push services.</param>
public sealed record WebPushSettings(WebPushProvider Provider, string? PublicKey, string? PrivateKey, string? Subject)
{
    public const string ProviderKey = "Notifications:WebPush:Provider";
    public const string PublicKeyKey = "Notifications:WebPush:PublicKey";
    public const string PrivateKeyKey = "Notifications:WebPush:PrivateKey";
    public const string SubjectKey = "Notifications:WebPush:Subject";

    /// <summary>
    /// The public key of the fake: a real P-256 point, so a browser in a local run accepts it; nothing signs with its
    /// pair, and the fake sends nothing.
    /// </summary>
    public const string FakePublicKey =
        "BLHZVX9AzejQt21MqC9Dfm6CnP2JNL9KJ2VC9uGk1bZ6DZKfFZu7yMs8V3R9dpUBNuwcQHG2CxLWtE5BV8QrTsY";

    /// <summary>Whether push is on: the key is given out and the new notifications are sent.</summary>
    public bool Enabled => Provider != WebPushProvider.Off;

    /// <summary>The settings of browser push, in the API host and in the workers.</summary>
    public static IReadOnlyList<Setting> All { get; } =
    [
        new(ProviderKey, "browser push: Off (none), Vapid (the browsers' push services with the VAPID keys), or Fake for tests and a developer's machine")
        {
            Default = nameof(WebPushProvider.Off),
            AllowedValues = Enum.GetNames<WebPushProvider>(),
        },
        new(PublicKeyKey, "public VAPID key, base64url of the uncompressed P-256 point (65 bytes)")
        {
            RequiredWhen = IsVapid,
        },
        new(PrivateKeyKey, "private VAPID key, base64url of the P-256 scalar (32 bytes)")
        {
            Secret = true,
            RequiredWhen = IsVapid,
        },
        new(SubjectKey, "contact of the operator for the push services: mailto:address or an https: address")
        {
            RequiredWhen = IsVapid,
        },
    ];

    /// <summary>The settings as configured; the fake always has <see cref="FakePublicKey"/>.</summary>
    public static WebPushSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var provider = Enum.TryParse<WebPushProvider>(configuration[ProviderKey], ignoreCase: true, out var p)
            ? p
            : WebPushProvider.Off;
        return provider switch
        {
            WebPushProvider.Vapid => new WebPushSettings(
                provider, configuration[PublicKeyKey], configuration[PrivateKeyKey], configuration[SubjectKey]),
            WebPushProvider.Fake => new WebPushSettings(provider, FakePublicKey, null, "mailto:push@example.test"),
            _ => new WebPushSettings(provider, null, null, null),
        };
    }

    private static bool IsVapid(IConfiguration configuration) =>
        string.Equals(configuration[ProviderKey], nameof(WebPushProvider.Vapid), StringComparison.OrdinalIgnoreCase);
}
