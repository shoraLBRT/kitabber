namespace Platform.Modules.Media.ImageChecks;

/// <summary>Where the check of an uploaded image for explicit content stands (E15-19, ADR-0187).</summary>
public enum ImageCheckStatus
{
    /// <summary>Not an image, or uploaded before the check: nothing to decide.</summary>
    None,

    /// <summary>Uploaded, the check is queued: the image is shown meanwhile.</summary>
    Pending,

    /// <summary>The classifier scored it below the threshold.</summary>
    Passed,

    /// <summary>Scored at or above the threshold: hidden from every reader until a moderator decides.</summary>
    Held,

    /// <summary>Held, then approved by a moderator: shown again.</summary>
    Approved,

    /// <summary>Held, then rejected by a moderator: never served or attached again, the original is removed.</summary>
    Rejected,

    /// <summary>Not checked: the check is off, or the original was gone. The image is shown.</summary>
    Unchecked,
}

/// <summary>
/// The classifier of images for explicit content (E15-19, ADR-0187): a local model or an external service chosen by
/// <c>Media:ImageCheck:Provider</c>; the fake in tests and on a developer's machine. A failure to reach it throws; the
/// bus retries.
/// </summary>
public interface IImageClassifier
{
    /// <summary>
    /// The risk that the image in <paramref name="content"/> (read from its current position to the end) is explicit,
    /// from 0 (surely not) to 1 (surely is).
    /// </summary>
    Task<double> ScoreAsync(Stream content, string contentType, CancellationToken cancellationToken);
}

/// <summary>Which classifier checks images (ADR-0187).</summary>
public enum ImageClassifierProvider
{
    /// <summary>No check: every image is left unchecked and shown. The default until a real classifier is connected.</summary>
    Off,

    /// <summary>The fake of tests and of a developer's machine (<see cref="FakeImageClassifier"/>).</summary>
    Fake,
}

/// <summary>The check of images (ADR-0187).</summary>
/// <param name="Provider">The classifier.</param>
/// <param name="Threshold">The score from which an image is held for a moderator, above 0 and at most 1.</param>
public sealed record ImageCheckSettings(ImageClassifierProvider Provider, double Threshold)
{
    public const double DefaultThreshold = 0.8;
}

/// <summary>The classifier when the check is off: the consumer never asks it (ADR-0187).</summary>
internal sealed class OffImageClassifier : IImageClassifier
{
    public Task<double> ScoreAsync(Stream content, string contentType, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The check of images is off (Media:ImageCheck:Provider=Off).");
}
