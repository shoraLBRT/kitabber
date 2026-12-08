using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;

namespace Platform.Modules.Messages;

/// <summary>The thresholds of the antispam of private messages (E13-09, ADR-0218), read once at start.</summary>
/// <param name="NewDialogsPerDay">How many dialogs a new account starts in 24 hours; 0 turns the limit off.</param>
/// <param name="RepeatRecipients">How many people may get the same text in the window; 0 turns the check off.</param>
/// <param name="RepeatWindowMinutes">The window those people are counted in.</param>
public sealed record MessageLimits(int NewDialogsPerDay = 10, int RepeatRecipients = 5, int RepeatWindowMinutes = 1440)
{
    public static MessageLimits Default { get; } = new();

    public TimeSpan RepeatWindow => TimeSpan.FromMinutes(RepeatWindowMinutes);
}

/// <summary>The settings of the antispam of private messages (ADR-0007, ADR-0218); described in docs/CONFIG.md.</summary>
public static class MessageAntispamSettings
{
    public const string NewDialogsPerDayKey = "Messages:Antispam:NewDialogsPerDay";

    public const string RepeatRecipientsKey = "Messages:Antispam:RepeatRecipients";

    public const string RepeatWindowMinutesKey = "Messages:Antispam:RepeatWindowMinutes";

    public const int CountLimit = 1000;

    /// <summary>The longest window: a week.</summary>
    public const int WindowLimit = 10080;

    public static IReadOnlyList<Setting> All { get; } =
    [
        new(NewDialogsPerDayKey, $"how many dialogs a new account starts in 24 hours, 0 (no limit) to {CountLimit}")
        {
            Default = Text(MessageLimits.Default.NewDialogsPerDay),
        },
        new(RepeatRecipientsKey, $"how many people get the same text before it is refused, 0 (no limit) to {CountLimit}")
        {
            Default = Text(MessageLimits.Default.RepeatRecipients),
        },
        new(RepeatWindowMinutesKey, $"the window those people are counted in, minutes, 1 to {WindowLimit}")
        {
            Default = Text(MessageLimits.Default.RepeatWindowMinutes),
        },
    ];

    /// <summary>The thresholds; a value that is not a whole number within its limits stops the host.</summary>
    public static MessageLimits ReadLimits(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var fallback = MessageLimits.Default;
        return new MessageLimits(
            Read(configuration, NewDialogsPerDayKey, 0, CountLimit, fallback.NewDialogsPerDay),
            Read(configuration, RepeatRecipientsKey, 0, CountLimit, fallback.RepeatRecipients),
            Read(configuration, RepeatWindowMinutesKey, 1, WindowLimit, fallback.RepeatWindowMinutes));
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
