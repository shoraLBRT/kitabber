using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;

namespace Platform.Modules.Posts;

/// <summary>
/// The model that writes the summaries of posts (E17-11, ADR-0271): an external service behind an interface, with a fake
/// for the tests and a developer's machine. It receives the public text of a post and nothing else.
/// </summary>
public interface ISummaryProvider
{
    /// <summary>The provider's name, kept with each summary.</summary>
    string Name { get; }

    /// <summary>A short summary of <paramref name="text"/> in its language; throws when the provider fails.</summary>
    Task<string> SummarizeAsync(string text, CancellationToken ct);
}

/// <summary>
/// The fake provider (ADR-0271): the first sentences of the text, up to about two hundred and fifty characters. No
/// network, the same answer for the same text.
/// </summary>
public sealed class FakeSummaryProvider : ISummaryProvider
{
    private const int _length = 250;

    public string Name => "fake";

    public Task<string> SummarizeAsync(string text, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(text);
        ct.ThrowIfCancellationRequested();
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var summary = new System.Text.StringBuilder();
        foreach (var sentence in flat.Split(". ", StringSplitOptions.RemoveEmptyEntries))
        {
            if (summary.Length > 0 && summary.Length + sentence.Length > _length)
            {
                break;
            }

            summary.Append(summary.Length > 0 ? " " : string.Empty).Append(sentence.TrimEnd('.')).Append('.');
        }

        return Task.FromResult(summary.ToString());
    }
}

/// <summary>Which provider writes the summaries.</summary>
public enum SummaryProviderKind
{
    /// <summary>No summaries: the default until the owner picks a provider (ADR-0271).</summary>
    None,

    /// <summary>The fake, for the tests and a developer's machine.</summary>
    Fake,
}

/// <summary>The settings of the automatic summaries in the workers (ADR-0271); each is described in docs/CONFIG.md.</summary>
/// <param name="Provider">Which provider writes them; <see cref="SummaryProviderKind.None"/> asks for none.</param>
/// <param name="MinLength">The shortest text, in characters, that gets a summary.</param>
/// <param name="Interval">The pause between passes; <see cref="TimeSpan.Zero"/> runs none on this instance.</param>
/// <param name="Timeout">The longest wait for one answer of the provider.</param>
/// <param name="HourlyLimit">The most attempts started in an hour: the budget of the provider.</param>
public sealed record PostSummarySettings(
    SummaryProviderKind Provider, int MinLength, TimeSpan Interval, TimeSpan Timeout, int HourlyLimit)
{
    public const string ProviderKey = "Posts:Summaries:Provider";
    public const string MinLengthKey = "Posts:Summaries:MinLength";
    public const string IntervalSecondsKey = "Posts:Summaries:IntervalSeconds";
    public const string TimeoutSecondsKey = "Posts:Summaries:TimeoutSeconds";
    public const string HourlyLimitKey = "Posts:Summaries:HourlyLimit";

    public const int DefaultMinLength = 3000;
    public const int DefaultIntervalSeconds = 30;
    public const int DefaultTimeoutSeconds = 30;
    public const int DefaultHourlyLimit = 120;

    private const int _minLengthFloor = 200;
    private const int _minLengthLimit = 100_000;
    private const int _intervalLimit = 86_400;
    private const int _timeoutLimit = 600;
    private const int _hourlyLimitCeiling = 100_000;

    /// <summary>The settings as the workers declare them.</summary>
    public static IReadOnlyList<Setting> All { get; } =
    [
        new(ProviderKey, "provider of the automatic summaries of posts: None (no summaries) or Fake (tests and a developer's machine)")
        {
            Default = nameof(SummaryProviderKind.None),
            AllowedValues = Enum.GetNames<SummaryProviderKind>(),
        },
        new(MinLengthKey, $"the shortest text of a post, in characters, that gets a summary, {_minLengthFloor} to {_minLengthLimit}")
        {
            Default = DefaultMinLength.ToString(CultureInfo.InvariantCulture),
        },
        new(IntervalSecondsKey, $"seconds between passes that generate the asked summaries, 0 to {_intervalLimit}")
        {
            Default = DefaultIntervalSeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(TimeoutSecondsKey, $"seconds to wait for one answer of the provider of summaries, 1 to {_timeoutLimit}")
        {
            Default = DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(HourlyLimitKey, $"the most summaries attempted in an hour, 0 to {_hourlyLimitCeiling}")
        {
            Default = DefaultHourlyLimit.ToString(CultureInfo.InvariantCulture),
        },
    ];

    /// <summary>Reads the settings; a value out of its range stops the host.</summary>
    public static PostSummarySettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var provider = configuration[ProviderKey];
        var kind = string.IsNullOrWhiteSpace(provider)
            ? SummaryProviderKind.None
            : Enum.TryParse<SummaryProviderKind>(provider, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : throw new InvalidOperationException($"{ProviderKey}: '{provider}' is not None or Fake.");
        return new(
            kind,
            Whole(configuration, MinLengthKey, DefaultMinLength, _minLengthFloor, _minLengthLimit),
            TimeSpan.FromSeconds(Whole(configuration, IntervalSecondsKey, DefaultIntervalSeconds, 0, _intervalLimit)),
            TimeSpan.FromSeconds(Whole(configuration, TimeoutSecondsKey, DefaultTimeoutSeconds, 1, _timeoutLimit)),
            Whole(configuration, HourlyLimitKey, DefaultHourlyLimit, 0, _hourlyLimitCeiling));
    }

    private static int Whole(IConfiguration configuration, string key, int fallback, int min, int max)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number >= min && number <= max
                ? number
                : throw new InvalidOperationException($"{key}: '{value}' is not a whole number from {min} to {max}.");
    }
}
