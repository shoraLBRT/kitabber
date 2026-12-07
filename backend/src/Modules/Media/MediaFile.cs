using Platform.Modules.Media.ImageChecks;
using Platform.Modules.Media.Images;
using Platform.Modules.Media.Scanning;
using Platform.Modules.Media.Uploads;

namespace Platform.Modules.Media;

/// <summary>
/// An uploaded file (ADR-0030): its original in the object storage under <see cref="StorageKey"/>, bound to the
/// account that uploaded it. The owner is known only by the account_id (FR-ID-1). The type and the size are the ones
/// the content showed, not the ones the client declared.
/// </summary>
public sealed class MediaFile
{
    /// <summary>The longest original file name kept; a longer one is cut.</summary>
    public const int FileNameMaxLength = 255;

    /// <summary>The longest name of a threat kept.</summary>
    public const int ThreatMaxLength = 255;

    public Guid Id { get; init; }

    /// <summary>The account that uploaded the file.</summary>
    public Guid OwnerAccountId { get; init; }

    public MediaKind Kind { get; init; }

    /// <summary>The MIME type recognised by content (<see cref="FileFormats"/>).</summary>
    public string ContentType { get; init; } = string.Empty;

    /// <summary>The size of the original in bytes.</summary>
    public long Size { get; init; }

    /// <summary>The key of the original in the storage: random, unrelated to anything else here (<see cref="Storage.StorageKeys"/>).</summary>
    public string StorageKey { get; init; } = string.Empty;

    /// <summary>The name the file had on the uploader's device, for downloads; never part of the key.</summary>
    public string? FileName { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The dominant colour of an image as <c>#rrggbb</c> (ADR-0067); <c>null</c> for other files and for an image without a preview.</summary>
    public string? PreviewColor { get; init; }

    /// <summary>The tiny WebP an image is shown blurred as until it loads (ADR-0067); <c>null</c> like <see cref="PreviewColor"/>.</summary>
    public byte[]? PreviewImage { get; init; }

    /// <summary>
    /// Whether the file is a picture of a private message (E13-04, ADR-0215): it has no public link, no other content may
    /// name it, and only the module that keeps the message serves it, to those who may read the message.
    /// </summary>
    public bool IsPrivate { get; init; }

    /// <summary>The width of a private picture in pixels, as it is stored; <c>null</c> for other files.</summary>
    public int? Width { get; init; }

    /// <summary>The height of a private picture in pixels, as it is stored; <c>null</c> for other files.</summary>
    public int? Height { get; init; }

    /// <summary>The antivirus check (E06-12, ADR-0182): <see cref="ScanStatus.Pending"/> from the upload until the worker answers.</summary>
    public ScanStatus Scan { get; private set; }

    /// <summary>What the antivirus found in an infected file; <c>null</c> otherwise.</summary>
    public string? Threat { get; private set; }

    /// <summary>How many times the worker began the check.</summary>
    public int ScanAttempts { get; private set; }

    /// <summary>When the check ended, found something or gave up; <c>null</c> while it is pending.</summary>
    public DateTimeOffset? ScannedAt { get; private set; }

    /// <summary>
    /// The check of an image for explicit content (E15-19, ADR-0187): <see cref="ImageCheckStatus.Pending"/> from the
    /// upload of an image until the worker answers, <see cref="ImageCheckStatus.None"/> for other files.
    /// </summary>
    public ImageCheckStatus ImageCheck { get; private set; }

    /// <summary>The risk the classifier gave the image, from 0 to 1; <c>null</c> until it answers.</summary>
    public double? RiskScore { get; private set; }

    /// <summary>When the check of the image or the moderator's decision last changed <see cref="ImageCheck"/>.</summary>
    public DateTimeOffset? ImageCheckedAt { get; private set; }

    /// <summary>Whether readers do not see the image: held for a moderator or rejected by one.</summary>
    public bool IsImageHidden => ImageCheck is ImageCheckStatus.Held or ImageCheckStatus.Rejected;

    /// <summary>
    /// The classifier scored the image <paramref name="score"/>: at or above <paramref name="threshold"/> it is held.
    /// Returns whether it was held.
    /// </summary>
    public bool ImageChecked(double score, double threshold, DateTimeOffset at)
    {
        RiskScore = Math.Clamp(score, 0, 1);
        ImageCheck = RiskScore >= threshold ? ImageCheckStatus.Held : ImageCheckStatus.Passed;
        ImageCheckedAt = at;
        return ImageCheck == ImageCheckStatus.Held;
    }

    /// <summary>The image is left unchecked: the check is off, or the original is gone.</summary>
    public void ImageCheckSkipped(DateTimeOffset at)
    {
        ImageCheck = ImageCheckStatus.Unchecked;
        ImageCheckedAt = at;
    }

    /// <summary>
    /// A moderator decided about a held image: approved, it is shown again; rejected, never again. Returns whether the
    /// image was held: anything else is left as it is.
    /// </summary>
    public bool ImageReviewed(bool approved, DateTimeOffset at)
    {
        if (ImageCheck != ImageCheckStatus.Held)
        {
            return false;
        }

        ImageCheck = approved ? ImageCheckStatus.Approved : ImageCheckStatus.Rejected;
        ImageCheckedAt = at;
        return true;
    }

    /// <summary>The worker begins the check once more.</summary>
    public void StartScan() => ScanAttempts++;

    /// <summary>The check ended with <paramref name="verdict"/> at <paramref name="at"/>.</summary>
    public void Scanned(ScanVerdict verdict, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        Scan = verdict.IsInfected ? ScanStatus.Infected : ScanStatus.Clean;
        Threat = verdict.Threat?[..Math.Min(verdict.Threat.Length, ThreatMaxLength)];
        ScannedAt = at;
    }

    /// <summary>The check was given up at <paramref name="at"/>: the scanner could not be reached.</summary>
    public void ScanGivenUp(DateTimeOffset at)
    {
        Scan = ScanStatus.Unchecked;
        ScannedAt = at;
    }

    /// <summary>
    /// A file of <paramref name="ownerAccountId"/>, saved under <paramref name="storageKey"/> at
    /// <paramref name="createdAt"/>, with the <paramref name="preview"/> of an image when it has one;
    /// with a <paramref name="privateSize"/> it is a picture of a private message of that size (<see cref="IsPrivate"/>).
    /// </summary>
    public static MediaFile Create(
        Guid ownerAccountId,
        FileFormat format,
        long size,
        string storageKey,
        string? fileName,
        DateTimeOffset createdAt,
        ImagePreviewData? preview = null,
        (int Width, int Height)? privateSize = null)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageKey);
        if (ownerAccountId == Guid.Empty)
        {
            throw new ArgumentException("A media file needs its owner's account_id.", nameof(ownerAccountId));
        }

        // Only the last part of a path: some browsers send the full path from Windows, with backslashes. Control
        // characters (a line break, a NUL) never reach the name a download is saved under (ADR-0158).
        var clean = fileName is null ? null : new string([.. fileName.Where(c => !char.IsControl(c))]);
        var name = Path.GetFileName(clean?.Trim().Replace('\\', '/'));
        return new MediaFile
        {
            Id = Guid.CreateVersion7(createdAt),
            OwnerAccountId = ownerAccountId,
            Kind = format.Kind,
            ContentType = format.ContentType,
            Size = size,
            StorageKey = storageKey,
            FileName = string.IsNullOrEmpty(name) ? null : name[..Math.Min(name.Length, FileNameMaxLength)],
            CreatedAt = createdAt,
            PreviewColor = preview?.Color,
            PreviewImage = preview?.Image,
            IsPrivate = privateSize is not null,
            Width = privateSize?.Width,
            Height = privateSize?.Height,
            Scan = ScanStatus.Pending,
            ImageCheck = format.Kind == MediaKind.Image ? ImageCheckStatus.Pending : ImageCheckStatus.None,
        };
    }
}
