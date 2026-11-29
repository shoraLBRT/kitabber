namespace Platform.Modules.Media.Videos;

/// <summary>What probing a source showed (ADR-0135).</summary>
/// <param name="Width">The width as shown, after the rotation the file asks for.</param>
/// <param name="Height">The height as shown, after the rotation the file asks for.</param>
/// <param name="Duration">The duration.</param>
public sealed record VideoProbe(int Width, int Height, TimeSpan Duration);

/// <summary>One quality of the HLS ladder (ADR-0135).</summary>
/// <param name="Name">The name and the file stem of its playlist, such as <c>720p</c>.</param>
/// <param name="Width">The frame width, even.</param>
/// <param name="Height">The frame height, even.</param>
/// <param name="VideoKbps">The largest video bit rate in kilobits per second.</param>
/// <param name="AudioKbps">The audio bit rate in kilobits per second.</param>
public sealed record VideoQuality(string Name, int Width, int Height, int VideoKbps, int AudioKbps)
{
    /// <summary>The bandwidth a player plans for, in bits per second (<c>BANDWIDTH</c> of the master playlist).</summary>
    public int Bandwidth => (VideoKbps + AudioKbps) * 1000;
}

/// <summary>One transcoding job: the source on the local disk and the folder the results go to.</summary>
/// <param name="SourcePath">The original, downloaded from the storage.</param>
/// <param name="OutputDirectory">An empty folder: the transcoder writes <c>&lt;quality&gt;.m3u8</c>, its segments and <see cref="PosterFileName"/>.</param>
/// <param name="Qualities">The qualities to make (<see cref="VideoLadder.For"/>).</param>
/// <param name="Probe">What probing the source showed.</param>
public sealed record VideoJob(string SourcePath, string OutputDirectory, IReadOnlyList<VideoQuality> Qualities, VideoProbe Probe)
{
    /// <summary>The poster's file name in the output folder.</summary>
    public const string PosterFileName = "poster.jpg";
}

/// <summary>
/// The transcoder of videos (E06-06, ADR-0135): FFmpeg in the workers container on a stand
/// (<see cref="FfmpegVideoTranscoder"/>), <see cref="FakeVideoTranscoder"/> in tests and on a machine without FFmpeg.
/// A source it cannot read throws <see cref="UnreadableVideoException"/>; any other exception is taken as a failure
/// that may pass and is retried.
/// </summary>
public interface IVideoTranscoder
{
    /// <summary>The size and the duration of the source at <paramref name="sourcePath"/>.</summary>
    Task<VideoProbe> ProbeAsync(string sourcePath, CancellationToken cancellationToken);

    /// <summary>Makes every quality of <paramref name="job"/> and the poster, reporting the share done from 0 to 1.</summary>
    Task TranscodeAsync(VideoJob job, IProgress<double> progress, CancellationToken cancellationToken);
}

/// <summary>The source is not a video the transcoder can read: retrying will not help.</summary>
public sealed class UnreadableVideoException : Exception
{
    public UnreadableVideoException()
    {
    }

    public UnreadableVideoException(string message)
        : base(message)
    {
    }

    public UnreadableVideoException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
