namespace Platform.Modules.Media.Loops;

/// <summary>Where the conversion of an animated GIF into a looping video stands (E06-08, ADR-0164).</summary>
public enum LoopStatus
{
    /// <summary>Uploaded and queued; no worker has taken it yet.</summary>
    Pending = 1,

    /// <summary>A worker is converting it.</summary>
    Processing = 2,

    /// <summary>The video is in the storage: readers get it in place of the GIF.</summary>
    Ready = 3,

    /// <summary>No video: the GIF stays an image; <see cref="MediaLoop.Failure"/> says why.</summary>
    Failed = 4,
}

/// <summary>
/// The looping video of an animated GIF (E06-08, ADR-0164): one row per uploaded GIF of more than one frame, created
/// with the upload. A worker converts the GIF into a muted MP4 (H.264) and WebM (VP9) under <see cref="OutputKey"/>;
/// the GIF itself stays the original and the image of every place that cannot play the video.
/// </summary>
public sealed class MediaLoop
{
    /// <summary>The GIF cannot be read as an animation (permanent: not retried).</summary>
    public const string UnreadableFailure = "gif_unreadable";

    /// <summary>The GIF has more frames or lasts longer than <c>Media:GifVideo:*</c> allow (permanent).</summary>
    public const string TooLongFailure = "gif_too_long";

    /// <summary>The video came out no smaller than the GIF, so the GIF is kept (permanent).</summary>
    public const string NotSmallerFailure = "gif_not_smaller";

    /// <summary>Every attempt failed for a reason that might have passed (the worker, the storage).</summary>
    public const string ProcessingFailure = "gif_processing_failed";

    /// <summary>The media file (the GIF) this is the video of.</summary>
    public Guid FileId { get; init; }

    public LoopStatus Status { get; private set; }

    /// <summary>How many times a worker started on it.</summary>
    public int Attempts { get; private set; }

    /// <summary>One of the <c>*Failure</c> codes once <see cref="LoopStatus.Failed"/>, otherwise <c>null</c>.</summary>
    public string? Failure { get; private set; }

    /// <summary>The storage folder of the videos (<see cref="Storage.StorageKeys.NewLoop"/>).</summary>
    public string? OutputKey { get; private set; }

    /// <summary>The size of the MP4 in bytes, once ready.</summary>
    public long? Mp4Size { get; private set; }

    /// <summary>The size of the WebM in bytes, once ready; <c>null</c> when it was not smaller than the GIF.</summary>
    public long? WebmSize { get; private set; }

    /// <summary>The frames of the GIF, once read.</summary>
    public int? Frames { get; private set; }

    /// <summary>One pass of the animation in milliseconds, once read.</summary>
    public int? DurationMs { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>The conversion of the new GIF <paramref name="fileId"/>, queued at <paramref name="at"/>.</summary>
    public static MediaLoop Queue(Guid fileId, DateTimeOffset at) => new()
    {
        FileId = fileId,
        Status = LoopStatus.Pending,
        UpdatedAt = at,
    };

    /// <summary>Nothing is left to do: it is ready or has failed for good.</summary>
    public bool IsFinished => Status is LoopStatus.Ready or LoopStatus.Failed;

    /// <summary>A worker starts another attempt.</summary>
    public void Start(DateTimeOffset at)
    {
        EnsureNotFinished();
        Attempts++;
        Status = LoopStatus.Processing;
        UpdatedAt = at;
    }

    /// <summary>The GIF was read: its frames and one pass of it.</summary>
    public void Describe(GifInfo gif)
    {
        ArgumentNullException.ThrowIfNull(gif);
        Frames = gif.Frames;
        DurationMs = (int)Math.Min(int.MaxValue, Math.Round(gif.Duration.TotalMilliseconds));
    }

    /// <summary>The videos are in the storage under <paramref name="outputKey"/>.</summary>
    public void Complete(string outputKey, long mp4Size, long? webmSize, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputKey);
        EnsureNotFinished();
        OutputKey = outputKey;
        Mp4Size = mp4Size;
        WebmSize = webmSize;
        Status = LoopStatus.Ready;
        Failure = null;
        UpdatedAt = at;
    }

    /// <summary>The conversion gives up with <paramref name="failure"/>: the GIF stays an image.</summary>
    public void Fail(string failure, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failure);
        EnsureNotFinished();
        Status = LoopStatus.Failed;
        Failure = failure;
        UpdatedAt = at;
    }

    private void EnsureNotFinished()
    {
        if (IsFinished)
        {
            throw new InvalidOperationException($"The loop of {FileId} is already {Status}.");
        }
    }
}
