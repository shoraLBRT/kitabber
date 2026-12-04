using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;

namespace Platform.Modules.Moderation;

/// <summary>The thresholds of the repeated texts (E15-08, ADR-0172), read once at start.</summary>
/// <param name="DuplicateWindowMinutes">How long the same text of the same author in another content is refused.</param>
/// <param name="CrossAuthorThreshold">How many different authors of the same text send it to review.</param>
/// <param name="CrossAuthorWindowMinutes">The window those authors are counted in.</param>
/// <param name="DuplicateMinLength">The shortest normalized text checked for repeats.</param>
/// <param name="PremoderatedPosts">
/// How many first posts of a new account wait for a moderator before they are seen (E15-09, ADR-0188); 0 turns
/// premoderation off.
/// </param>
public sealed record AntispamLimits(
    int DuplicateWindowMinutes = 10,
    int CrossAuthorThreshold = 3,
    int CrossAuthorWindowMinutes = 60,
    int DuplicateMinLength = 30,
    int PremoderatedPosts = 3)
{
    public static AntispamLimits Default { get; } = new();

    public TimeSpan DuplicateWindow => TimeSpan.FromMinutes(DuplicateWindowMinutes);

    public TimeSpan CrossAuthorWindow => TimeSpan.FromMinutes(CrossAuthorWindowMinutes);

    /// <summary>How long a fingerprint is kept: the longer window.</summary>
    public TimeSpan Kept => DuplicateWindow > CrossAuthorWindow ? DuplicateWindow : CrossAuthorWindow;
}

/// <summary>The settings of the antispam (ADR-0007, ADR-0172); each is described in docs/CONFIG.md.</summary>
public static class AntispamSettings
{
    public const string DuplicateWindowMinutesKey = "Moderation:Antispam:DuplicateWindowMinutes";

    public const string CrossAuthorThresholdKey = "Moderation:Antispam:CrossAuthorThreshold";

    public const string CrossAuthorWindowMinutesKey = "Moderation:Antispam:CrossAuthorWindowMinutes";

    public const string DuplicateMinLengthKey = "Moderation:Antispam:DuplicateMinLength";

    /// <summary>How many first posts of a new account are premoderated (E15-09, ADR-0188).</summary>
    public const string PremoderatedPostsKey = "Moderation:Premoderation:FirstPosts";

    /// <summary>The longest window: a week.</summary>
    public const int WindowLimit = 10080;

    public const int ThresholdLimit = 1000;

    /// <summary>The longest shortest text: above the longest post, it turns the check of repeats off.</summary>
    public const int MinLengthLimit = 1_000_000;

    public static IReadOnlyList<Setting> All { get; } =
    [
        new(DuplicateWindowMinutesKey, $"how long the same text of one author is refused elsewhere, minutes, 1 to {WindowLimit}")
        {
            Default = Text(AntispamLimits.Default.DuplicateWindowMinutes),
        },
        new(CrossAuthorThresholdKey, $"how many authors of the same text send it to review, 2 to {ThresholdLimit}")
        {
            Default = Text(AntispamLimits.Default.CrossAuthorThreshold),
        },
        new(CrossAuthorWindowMinutesKey, $"the window those authors are counted in, minutes, 1 to {WindowLimit}")
        {
            Default = Text(AntispamLimits.Default.CrossAuthorWindowMinutes),
        },
        new(DuplicateMinLengthKey, $"the shortest normalized text checked for repeats, 1 to {MinLengthLimit}")
        {
            Default = Text(AntispamLimits.Default.DuplicateMinLength),
        },
        new(PremoderatedPostsKey, $"how many first posts of a new account wait for a moderator, 0 (off) to {ThresholdLimit}")
        {
            Default = Text(AntispamLimits.Default.PremoderatedPosts),
        },
    ];

    /// <summary>The thresholds; a value that is not a whole number within its limits stops the host.</summary>
    public static AntispamLimits ReadLimits(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var fallback = AntispamLimits.Default;
        return new AntispamLimits(
            Read(configuration, DuplicateWindowMinutesKey, 1, WindowLimit, fallback.DuplicateWindowMinutes),
            Read(configuration, CrossAuthorThresholdKey, 2, ThresholdLimit, fallback.CrossAuthorThreshold),
            Read(configuration, CrossAuthorWindowMinutesKey, 1, WindowLimit, fallback.CrossAuthorWindowMinutes),
            Read(configuration, DuplicateMinLengthKey, 1, MinLengthLimit, fallback.DuplicateMinLength),
            Read(configuration, PremoderatedPostsKey, 0, ThresholdLimit, fallback.PremoderatedPosts));
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static int Read(IConfiguration configuration, string key, int min, int max, int fallback)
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
