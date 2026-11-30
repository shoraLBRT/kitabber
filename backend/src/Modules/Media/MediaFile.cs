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

    /// <summary>The antivirus check (E06-12, ADR-0182): <see cref="ScanStatus.Pending"/> from the upload until the worker answers.</summary>
    public ScanStatus Scan { get; private set; }

    /// <summary>What the antivirus found in an infected file; <c>null</c> otherwise.</summary>
    public string? Threat { get; private set; }

    /// <summary>How many times the worker began the check.</summary>
    public int ScanAttempts { get; private set; }

    /// <summary>When the check ended, found something or gave up; <c>null</c> while it is pending.</summary>
    public DateTimeOffset? ScannedAt { get; private set; }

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
    /// <paramref name="createdAt"/>, with the <paramref name="preview"/> of an image when it has one.
    /// </summary>
    public static MediaFile Create(
        Guid ownerAccountId,
        FileFormat format,
        long size,
        string storageKey,
        string? fileName,
        DateTimeOffset createdAt,
        ImagePreviewData? preview = null)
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
            Scan = ScanStatus.Pending,
        };
    }
}
