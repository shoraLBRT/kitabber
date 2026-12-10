using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;

namespace Platform.Analytics;

/// <summary>Where the events for analytics go: <c>Analytics:Provider</c> in configuration.</summary>
public enum AnalyticsProvider
{
    /// <summary>Nowhere, the default: no event is buffered and nothing is delivered.</summary>
    Off,

    /// <summary>ClickHouse at <c>Analytics:ClickHouse:Url</c>.</summary>
    ClickHouse,

    /// <summary>The fake for tests: the rows stay in the memory of the workers.</summary>
    InMemory,
}

/// <summary>The settings of the analytics events (ADR-0234); each is described in docs/CONFIG.md.</summary>
public static class AnalyticsSettings
{
    public const string ProviderKey = "Analytics:Provider";
    public const string MaxPendingKey = "Analytics:MaxPending";
    public const string DeliverySecondsKey = "Analytics:DeliverySeconds";
    public const string UrlKey = "Analytics:ClickHouse:Url";
    public const string DatabaseKey = "Analytics:ClickHouse:Database";
    public const string UserKey = "Analytics:ClickHouse:User";
    public const string PasswordKey = "Analytics:ClickHouse:Password";

    public const int DefaultMaxPending = 100_000;

    /// <summary>The most events of a stream that may wait: a batch is read into memory whole.</summary>
    public const int MaxPendingLimit = 1_000_000;

    public const int DefaultDeliverySeconds = 5;

    /// <summary>The longest pause between deliveries: an hour.</summary>
    public const int DeliverySecondsLimit = 3600;

    public const string DefaultDatabase = "platform";
    public const string DefaultUser = "platform";

    private static readonly Setting _provider =
        new(ProviderKey, "the analytics database: ClickHouse, InMemory for tests, or Off; the same in the API and the workers")
        {
            Default = nameof(AnalyticsProvider.Off),
            AllowedValues = Enum.GetNames<AnalyticsProvider>(),
        };

    /// <summary>What a host that appends events reads; it never talks to the database, so it needs no password.</summary>
    public static IReadOnlyList<Setting> Events { get; } =
    [
        _provider,
        new(MaxPendingKey, $"events of a stream that may wait for delivery, 1 to {MaxPendingLimit}; newer ones are dropped")
        {
            Default = DefaultMaxPending.ToString(CultureInfo.InvariantCulture),
        },
    ];

    /// <summary>What the workers read to deliver the events.</summary>
    public static IReadOnlyList<Setting> Delivery { get; } =
    [
        _provider,
        new(DeliverySecondsKey, $"seconds between deliveries to the analytics database, 1 to {DeliverySecondsLimit}")
        {
            Default = DefaultDeliverySeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(UrlKey, "HTTP interface of ClickHouse, for example http://clickhouse:8123") { RequiredWhen = UsesClickHouse },
        new(DatabaseKey, "database of ClickHouse that keeps the events; it must exist") { Default = DefaultDatabase },
        new(UserKey, "user of ClickHouse") { Default = DefaultUser },
        new(PasswordKey, "password of the ClickHouse user") { Secret = true, RequiredWhen = UsesClickHouse },
    ];

    /// <summary>
    /// What a host that reads the analytics database (the API, ADR-0251) reads. The address is optional: without it the
    /// numbers taken from there are unavailable, and the host works.
    /// </summary>
    public static IReadOnlyList<Setting> Reading { get; } =
    [
        new(UrlKey, "HTTP interface of ClickHouse for reading the statistics; without it they are unavailable"),
        new(DatabaseKey, "database of ClickHouse that keeps the events") { Default = DefaultDatabase },
        new(UserKey, "user of ClickHouse; the API only reads, with requests ClickHouse takes as read-only")
        {
            Default = DefaultUser,
        },
        new(PasswordKey, "password of the ClickHouse user") { Secret = true },
    ];

    /// <summary>
    /// Where the analytics database is read from: <c>null</c> when <c>Analytics:Provider</c> is not ClickHouse or no
    /// address is given.
    /// </summary>
    internal static ClickHouseOptions? ReadReading(IConfiguration configuration) =>
        ReadProvider(configuration) == AnalyticsProvider.ClickHouse && !string.IsNullOrWhiteSpace(configuration[UrlKey])
            ? ReadClickHouse(configuration)
            : null;

    /// <summary>The provider of <c>Analytics:Provider</c>; <see cref="AnalyticsProvider.Off"/> when it is empty.</summary>
    public static AnalyticsProvider ReadProvider(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration[ProviderKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            return AnalyticsProvider.Off;
        }

        return Enum.TryParse<AnalyticsProvider>(value, ignoreCase: true, out var provider) && Enum.IsDefined(provider)
            ? provider
            : throw new InvalidOperationException(
                $"{ProviderKey} = '{value}': expected one of {string.Join(", ", Enum.GetNames<AnalyticsProvider>())}.");
    }

    internal static int ReadMaxPending(IConfiguration configuration) =>
        ReadNumber(configuration, MaxPendingKey, DefaultMaxPending, MaxPendingLimit);

    internal static TimeSpan ReadDeliveryInterval(IConfiguration configuration) => TimeSpan.FromSeconds(
        ReadNumber(configuration, DeliverySecondsKey, DefaultDeliverySeconds, DeliverySecondsLimit));

    internal static ClickHouseOptions ReadClickHouse(IConfiguration configuration)
    {
        var url = configuration[UrlKey];
        return Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme is "http" or "https"
            ? new ClickHouseOptions(
                address!,
                Text(configuration, DatabaseKey, DefaultDatabase),
                Text(configuration, UserKey, DefaultUser),
                configuration[PasswordKey] ?? string.Empty)
            : throw new InvalidOperationException($"{UrlKey} = '{url}': expected an http or https address.");
    }

    private static bool UsesClickHouse(IConfiguration configuration) => string.Equals(
        configuration[ProviderKey], nameof(AnalyticsProvider.ClickHouse), StringComparison.OrdinalIgnoreCase);

    private static string Text(IConfiguration configuration, string key, string fallback) =>
        configuration[key] is { } value && !string.IsNullOrWhiteSpace(value) ? value : fallback;

    private static int ReadNumber(IConfiguration configuration, string key, int fallback, int limit)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number >= 1 && number <= limit
                ? number
                : throw new InvalidOperationException($"{key}: '{value}' is not a whole number from 1 to {limit}.");
    }
}
