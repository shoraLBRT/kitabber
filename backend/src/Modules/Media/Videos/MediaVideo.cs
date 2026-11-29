namespace Platform.Modules.Media.Videos;

/// <summary>Where the processing of an uploaded video stands (E06-06, ADR-0135).</summary>
public enum VideoStatus
{
    /// <summary>Uploaded and queued; no worker has taken it yet.</summary>
    Pending = 1,

    /// <summary>A worker is transcoding it; <see cref="MediaVideo.Progress"/> says how far.</summary>
    Processing = 2,

    /// <summary>Every quality and the poster are in the storage.</summary>
    Ready = 3,

    /// <summary>The processing gave up; <see cref="MediaVideo.Failure"/> says why.</summary>
    Failed = 4,
}

/// <summary>
/// The processing of an uploaded video (E06-06, ADR-0135): one row per video file, created with the upload. A worker
/// transcodes the original into HLS in several qualities and a poster under <see cref="OutputKey"/>; the row keeps the
/// status, the progress, the attempts and, once ready, what came out.
/// </summary>
public sealed class MediaVideo
{
    /// <summary>The source cannot be read as a video (permanent: not retried).</summary>
    public const string UnreadableFailure = "video_unreadable";

    /// <summary>The source is longer than <c>Media:Video:MaxDurationSeconds</c> (permanent: not retried).</summary>
    public const string TooLongFailure = "video_too_long";

    /// <summary>Every attempt failed for a reason that might have passed (the worker, the storage).</summary>
    public const string ProcessingFailure = "video_processing_failed";

    /// <summary>The media file this is the video of.</summary>
    public Guid FileId { get; init; }

    /// <summary>The account that uploaded it: the one whose pages hear about the progress.</summary>
    public Guid OwnerAccountId { get; init; }

    public VideoStatus Status { get; private set; }

    /// <summary>From 0 to 100.</summary>
    public int Progress { get; private set; }

    /// <summary>How many times a worker started on it.</summary>
    public int Attempts { get; private set; }

    /// <summary>One of the <c>*Failure</c> codes once <see cref="VideoStatus.Failed"/>, otherwise <c>null</c>.</summary>
    public string? Failure { get; private set; }

    /// <summary>The storage folder of the playlists, the segments and the poster (<see cref="Storage.StorageKeys.NewVideo"/>).</summary>
    public string? OutputKey { get; private set; }

    /// <summary>The width of the source as shown, once probed.</summary>
    public int? Width { get; private set; }

    /// <summary>The height of the source as shown, once probed.</summary>
    public int? Height { get; private set; }

    /// <summary>The duration in milliseconds, once probed.</summary>
    public int? DurationMs { get; private set; }

    /// <summary>The names of the qualities made, smallest first, such as <c>360p</c>; empty until ready.</summary>
    public List<string> Qualities { get; private set; } = [];

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>The processing of the new video <paramref name="fileId"/>, queued at <paramref name="at"/>.</summary>
    public static MediaVideo Queue(Guid fileId, Guid ownerAccountId, DateTimeOffset at) => new()
    {
        FileId = fileId,
        OwnerAccountId = ownerAccountId,
        Status = VideoStatus.Pending,
        UpdatedAt = at,
    };

    /// <summary>Nothing is left to do: it is ready or has failed for good.</summary>
    public bool IsFinished => Status is VideoStatus.Ready or VideoStatus.Failed;

    /// <summary>A worker starts another attempt.</summary>
    public void Start(DateTimeOffset at)
    {
        EnsureNotFinished();
        Attempts++;
        Status = VideoStatus.Processing;
        Progress = 0;
        UpdatedAt = at;
    }

    /// <summary>
    /// The worker got to <paramref name="percent"/>; <c>true</c> when that moved the progress on, so the pages are
    /// told. The progress never goes back within an attempt and stays below 100 until the video is ready.
    /// </summary>
    public bool Report(int percent, DateTimeOffset at)
    {
        var value = Math.Clamp(percent, 0, 99);
        if (Status != VideoStatus.Processing || value <= Progress)
        {
            return false;
        }

        Progress = value;
        UpdatedAt = at;
        return true;
    }

    /// <summary>The source was probed: its size as shown and its duration.</summary>
    public void Describe(int width, int height, TimeSpan duration)
    {
        Width = width;
        Height = height;
        DurationMs = (int)Math.Min(int.MaxValue, Math.Round(duration.TotalMilliseconds));
    }

    /// <summary>Everything is in the storage under <paramref name="outputKey"/>.</summary>
    public void Complete(string outputKey, IEnumerable<string> qualities, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputKey);
        EnsureNotFinished();
        OutputKey = outputKey;
        Qualities = [.. qualities];
        Status = VideoStatus.Ready;
        Progress = 100;
        Failure = null;
        UpdatedAt = at;
    }

    /// <summary>The processing gives up with <paramref name="failure"/>.</summary>
    public void Fail(string failure, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failure);
        EnsureNotFinished();
        Status = VideoStatus.Failed;
        Failure = failure;
        UpdatedAt = at;
    }

    private void EnsureNotFinished()
    {
        if (IsFinished)
        {
            throw new InvalidOperationException($"The video {FileId} is already {Status}.");
        }
    }
}
