using System.Globalization;
using System.Text;

namespace Platform.Modules.Media.ImageChecks;

/// <summary>
/// The classifier of tests and of a developer's machine (<c>Media:ImageCheck:Provider=Fake</c>, ADR-0187). It looks for
/// the marker <see cref="Marker"/> followed by two digits anywhere in the content and returns them as the score in
/// hundredths (<c>…KITABBER-RISK=93</c> is 0.93); an image without the marker scores <see cref="DefaultScore"/>. A test
/// may make the next calls fail (<see cref="FailuresLeft"/>) to see the retries.
/// </summary>
public sealed class FakeImageClassifier : IImageClassifier
{
    /// <summary>The marker of a score.</summary>
    public const string Marker = "KITABBER-RISK=";

    /// <summary>The score of an image without the marker.</summary>
    public const double DefaultScore = 0.02;

    private static readonly byte[] _marker = Encoding.ASCII.GetBytes(Marker);
    private int _failuresLeft;
    private int _calls;

    /// <summary>How many of the next calls throw as if the classifier were unreachable.</summary>
    public int FailuresLeft
    {
        get => Volatile.Read(ref _failuresLeft);
        set => Volatile.Write(ref _failuresLeft, value);
    }

    /// <summary>How many images were scored, failed calls included.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary><paramref name="image"/> with the marker of <paramref name="percent"/> appended after its data.</summary>
    public static byte[] Marked(byte[] image, int percent)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 99);
        return [.. image, .. Encoding.ASCII.GetBytes(Marker + percent.ToString("00", CultureInfo.InvariantCulture))];
    }

    public async Task<double> ScoreAsync(Stream content, string contentType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        Interlocked.Increment(ref _calls);
        if (Interlocked.Decrement(ref _failuresLeft) >= 0)
        {
            throw new IOException("The fake image classifier is unreachable.");
        }

        Interlocked.Exchange(ref _failuresLeft, 0);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        var data = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        var at = data.IndexOf(_marker);
        if (at < 0 || at + _marker.Length + 2 > data.Length)
        {
            return DefaultScore;
        }

        var digits = data.Slice(at + _marker.Length, 2);
        return char.IsAsciiDigit((char)digits[0]) && char.IsAsciiDigit((char)digits[1])
            ? ((digits[0] - '0') * 10 + (digits[1] - '0')) / 100.0
            : DefaultScore;
    }
}
