using System.Buffers.Binary;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;

namespace Platform.Modules.Posts;

/// <summary>An audio file a speech provider made: its bytes, an audio format the media storage accepts.</summary>
/// <param name="Content">The file: MP3, M4A, OGG/Opus, WAV or FLAC, recognised by content when it is stored.</param>
public sealed record SpeechAudio(byte[] Content);

/// <summary>
/// The speech synthesis that reads a post aloud (E17-12, ADR-0272): an external service behind an interface, with a fake
/// for the tests and a developer's machine. It receives the public text of a post and the voice, and nothing else.
/// </summary>
public interface ISpeechProvider
{
    /// <summary>The provider's name, kept with each reading.</summary>
    string Name { get; }

    /// <summary>The reading of <paramref name="text"/> in <paramref name="voice"/> (the provider's default when empty); throws when the provider fails.</summary>
    Task<SpeechAudio> SynthesizeAsync(string text, string voice, CancellationToken ct);
}

/// <summary>
/// The fake provider (ADR-0272): one second of silence as a WAV file made in code (8 kHz, 8 bit, mono — eight kilobytes),
/// which every browser plays. No network, the same answer for every text.
/// </summary>
public sealed class FakeSpeechProvider : ISpeechProvider
{
    private const int _sampleRate = 8000;
    private const int _headerLength = 44;

    public string Name => "fake";

    public Task<SpeechAudio> SynthesizeAsync(string text, string voice, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(text);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new SpeechAudio(Silence(_sampleRate)));
    }

    /// <summary>A WAV file of <paramref name="samples"/> silent samples at 8 kHz, 8 bit, mono.</summary>
    public static byte[] Silence(int samples)
    {
        var wav = new byte[_headerLength + samples];
        var span = wav.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], wav.Length - 8);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16); // the size of the format chunk
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1); // mono
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], _sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], _sampleRate); // bytes per second
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 1); // bytes per sample
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 8); // bits per sample
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], samples);
        span[_headerLength..].Fill(0x80); // the middle of unsigned 8-bit PCM: silence
        return wav;
    }
}

/// <summary>Which provider reads the posts aloud.</summary>
public enum SpeechProviderKind
{
    /// <summary>No readings: the default until the owner picks a provider (ADR-0272).</summary>
    None,

    /// <summary>The fake, for the tests and a developer's machine.</summary>
    Fake,
}

/// <summary>The settings of the readings of posts aloud in the workers (ADR-0272); each is described in docs/CONFIG.md.</summary>
/// <param name="Provider">Which provider reads; <see cref="SpeechProviderKind.None"/> makes none.</param>
/// <param name="Voice">The voice the provider reads in; empty for its default.</param>
/// <param name="MinLength">The shortest text, in characters, that is read aloud.</param>
/// <param name="MaxLength">The longest text, in characters, that is read aloud: the cost of one reading.</param>
/// <param name="Interval">The pause between passes; <see cref="TimeSpan.Zero"/> runs none on this instance.</param>
/// <param name="Timeout">The longest wait for one answer of the provider.</param>
/// <param name="HourlyLimit">The most attempts started in an hour: the budget of the provider.</param>
public sealed record PostAudioSettings(
    SpeechProviderKind Provider,
    string Voice,
    int MinLength,
    int MaxLength,
    TimeSpan Interval,
    TimeSpan Timeout,
    int HourlyLimit)
{
    public const string ProviderKey = "Posts:Audio:Provider";
    public const string VoiceKey = "Posts:Audio:Voice";
    public const string MinLengthKey = "Posts:Audio:MinLength";
    public const string MaxLengthKey = "Posts:Audio:MaxLength";
    public const string IntervalSecondsKey = "Posts:Audio:IntervalSeconds";
    public const string TimeoutSecondsKey = "Posts:Audio:TimeoutSeconds";
    public const string HourlyLimitKey = "Posts:Audio:HourlyLimit";

    public const int DefaultMinLength = 3000;
    public const int DefaultMaxLength = 30_000;
    public const int DefaultIntervalSeconds = 30;
    public const int DefaultTimeoutSeconds = 120;
    public const int DefaultHourlyLimit = 30;

    /// <summary>The longest name of a voice.</summary>
    public const int VoiceMaxLength = 64;

    private const int _lengthFloor = 200;
    private const int _lengthLimit = 200_000;
    private const int _intervalLimit = 86_400;
    private const int _timeoutLimit = 900;
    private const int _hourlyLimitCeiling = 100_000;

    /// <summary>The settings as the workers declare them.</summary>
    public static IReadOnlyList<Setting> All { get; } =
    [
        new(ProviderKey, "provider of the readings of posts aloud: None (no readings) or Fake (tests and a developer's machine)")
        {
            Default = nameof(SpeechProviderKind.None),
            AllowedValues = Enum.GetNames<SpeechProviderKind>(),
        },
        new(VoiceKey, $"the voice the provider reads posts in, up to {VoiceMaxLength} characters; empty for the provider's default"),
        new(MinLengthKey, $"the shortest text of a post, in characters, that is read aloud, {_lengthFloor} to {_lengthLimit}")
        {
            Default = DefaultMinLength.ToString(CultureInfo.InvariantCulture),
        },
        new(MaxLengthKey, $"the longest text of a post, in characters, that is read aloud, {_lengthFloor} to {_lengthLimit}")
        {
            Default = DefaultMaxLength.ToString(CultureInfo.InvariantCulture),
        },
        new(IntervalSecondsKey, $"seconds between passes that make the asked readings, 0 to {_intervalLimit}")
        {
            Default = DefaultIntervalSeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(TimeoutSecondsKey, $"seconds to wait for one answer of the speech provider, 1 to {_timeoutLimit}")
        {
            Default = DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
        },
        new(HourlyLimitKey, $"the most readings attempted in an hour, 0 to {_hourlyLimitCeiling}")
        {
            Default = DefaultHourlyLimit.ToString(CultureInfo.InvariantCulture),
        },
    ];

    /// <summary>Reads the settings; a value out of its range stops the host.</summary>
    public static PostAudioSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var provider = configuration[ProviderKey];
        var kind = string.IsNullOrWhiteSpace(provider)
            ? SpeechProviderKind.None
            : Enum.TryParse<SpeechProviderKind>(provider, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : throw new InvalidOperationException($"{ProviderKey}: '{provider}' is not None or Fake.");
        var voice = configuration[VoiceKey]?.Trim() ?? string.Empty;
        if (voice.Length > VoiceMaxLength)
        {
            throw new InvalidOperationException($"{VoiceKey}: the name is longer than {VoiceMaxLength} characters.");
        }

        var min = Whole(configuration, MinLengthKey, DefaultMinLength, _lengthFloor, _lengthLimit);
        var max = Whole(configuration, MaxLengthKey, DefaultMaxLength, _lengthFloor, _lengthLimit);
        if (max < min)
        {
            throw new InvalidOperationException($"{MaxLengthKey}: {max} is less than {MinLengthKey} {min}.");
        }

        return new(
            kind,
            voice,
            min,
            max,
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
