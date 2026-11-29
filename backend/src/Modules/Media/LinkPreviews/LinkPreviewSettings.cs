using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;
using Platform.Http.RateLimiting;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>Who reads links for previews (ADR-0138): the server over HTTP, or the fake for tests.</summary>
public enum LinkPreviewFetcherProvider
{
    Http,
    Fake,
}

/// <summary>The limits of reading a link for its preview (E06-10, ADR-0138); each one is described in docs/CONFIG.md.</summary>
/// <param name="Timeout">The whole reading of a link, redirects included.</param>
/// <param name="MaxBytes">The most bytes read from a page, counted after decompression; the reading stops there.</param>
/// <param name="AllowedPorts">The ports a link and its redirects may name.</param>
public sealed record LinkPreviewSettings(TimeSpan Timeout, int MaxBytes, IReadOnlySet<int> AllowedPorts)
{
    public const string FetcherKey = "Media:LinkPreview:Fetcher";
    public const string TimeoutSecondsKey = "Media:LinkPreview:TimeoutSeconds";
    public const string MaxBytesKey = "Media:LinkPreview:MaxBytes";
    public const string AllowedPortsKey = "Media:LinkPreview:AllowedPorts";

    /// <summary>The rate limit of <c>GET /api/v1/link-preview</c>: per account.</summary>
    public const string Policy = "media.link-preview";

    public const int DefaultTimeoutSeconds = 5;
    public const int DefaultMaxBytes = 1024 * 1024;
    public const string DefaultAllowedPorts = "80,443";

    /// <summary>Thirty links a minute per account: far more than pasting into the editor needs.</summary>
    public static RateLimitPolicy PolicyDefaults { get; } = new(30, TimeSpan.FromMinutes(1));

    public static LinkPreviewSettings Default { get; } =
        new(TimeSpan.FromSeconds(DefaultTimeoutSeconds), DefaultMaxBytes, new HashSet<int> { 80, 443 });

    public static IReadOnlyList<Setting> All { get; } =
    [
        new(FetcherKey, "who reads links for previews: Http, or Fake for tests (answers without the network)")
        {
            Default = nameof(LinkPreviewFetcherProvider.Http),
            AllowedValues = Enum.GetNames<LinkPreviewFetcherProvider>(),
        },
        new(TimeoutSecondsKey, "longest reading of a link for its preview in seconds, redirects included")
        {
            Default = DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(MaxBytesKey, "most bytes read from a page for its preview, after decompression")
        {
            Default = DefaultMaxBytes.ToString(CultureInfo.InvariantCulture),
        },
        new(AllowedPortsKey, "ports a previewed link and its redirects may name, comma-separated") { Default = DefaultAllowedPorts },
        .. RateLimitingSettings.Policy(Policy, PolicyDefaults, "link previews"),
    ];

    public static LinkPreviewFetcherProvider ReadFetcher(IConfiguration configuration) =>
        Enum.TryParse<LinkPreviewFetcherProvider>(configuration[FetcherKey], ignoreCase: true, out var provider)
            ? provider
            : LinkPreviewFetcherProvider.Http;

    /// <summary>The limits; a value that is not a positive whole number, or a port outside 1–65535, stops the host.</summary>
    public static LinkPreviewSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var seconds = ReadPositive(configuration, TimeoutSecondsKey, DefaultTimeoutSeconds);
        var bytes = ReadPositive(configuration, MaxBytesKey, DefaultMaxBytes);
        var ports = new HashSet<int>();
        var value = configuration[AllowedPortsKey] is { Length: > 0 } configured ? configured : DefaultAllowedPorts;
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            {
                throw new InvalidOperationException($"{AllowedPortsKey}: '{part}' is not a port.");
            }

            ports.Add(port);
        }

        return new LinkPreviewSettings(TimeSpan.FromSeconds(seconds), bytes, ports);
    }

    internal static int ReadPositive(IConfiguration configuration, string key, int fallback)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number
            : throw new InvalidOperationException($"{key}: '{value}' is not a positive whole number.");
    }
}
