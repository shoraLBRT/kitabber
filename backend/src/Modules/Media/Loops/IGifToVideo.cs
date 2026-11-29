namespace Platform.Modules.Media.Loops;

/// <summary>One conversion: the GIF on the local disk and the folder the videos go to (E06-08, ADR-0164).</summary>
/// <param name="SourcePath">The GIF, downloaded from the storage.</param>
/// <param name="OutputDirectory">An empty folder: the converter writes <see cref="Mp4FileName"/> and <see cref="WebmFileName"/>.</param>
/// <param name="Gif">What reading the GIF showed.</param>
public sealed record GifVideoJob(string SourcePath, string OutputDirectory, GifInfo Gif)
{
    /// <summary>The H.264 video, which every browser plays.</summary>
    public const string Mp4FileName = "loop.mp4";

    /// <summary>The VP9 video, smaller, for browsers without H.264; optional.</summary>
    public const string WebmFileName = "loop.webm";

    /// <summary>The longest side of the videos: a larger GIF is scaled down, a smaller one is never enlarged.</summary>
    public const int MaxSide = 1280;

    /// <summary>Whether <paramref name="name"/> is a file of a loop folder.</summary>
    public static bool IsFileName(string? name) => name is Mp4FileName or WebmFileName;

    /// <summary>The MIME type of a loop folder's file.</summary>
    public static string ContentTypeOf(string name) => name == WebmFileName ? "video/webm" : "video/mp4";
}

/// <summary>
/// The converter of animated GIFs into short muted looping videos (E06-08, ADR-0164): FFmpeg in the workers container on
/// a stand (<see cref="FfmpegGifToVideo"/>), <see cref="FakeGifToVideo"/> in tests and on a machine without FFmpeg,
/// chosen with the video transcoder by <c>Media:Video:Transcoder</c>. It writes <see cref="GifVideoJob.Mp4FileName"/>
/// and, when it can, <see cref="GifVideoJob.WebmFileName"/>. A source it cannot read throws
/// <see cref="Videos.UnreadableVideoException"/>; any other exception is a failure that may pass and is retried.
/// </summary>
public interface IGifToVideo
{
    /// <summary>Makes the videos of <paramref name="job"/>.</summary>
    Task ConvertAsync(GifVideoJob job, CancellationToken cancellationToken);
}
