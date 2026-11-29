using System.Globalization;
using Platform.Modules.Media.Videos;

namespace Platform.Modules.Media.Loops;

/// <summary>
/// <see cref="IGifToVideo"/> by FFmpeg run as a process in the workers container (ADR-0164), the same program as the
/// transcoding of videos (ADR-0135): one run makes the MP4 (H.264 main, <c>yuv420p</c>, <c>+faststart</c>), another the
/// WebM (VP9 at constant quality); both without sound, scaled down to <see cref="GifVideoJob.MaxSide"/> on the longer
/// side with even sides. The arguments come from <see cref="Mp4Arguments"/> and <see cref="WebmArguments"/>, which the
/// tests check; the processes themselves run only on a stand (no FFmpeg in tests or CI).
/// </summary>
public sealed class FfmpegGifToVideo(FfmpegOptions options) : IGifToVideo
{
    public async Task ConvertAsync(GifVideoJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var (mp4Exit, _) = await FfmpegVideoTranscoder.RunAsync(options.FfmpegPath, Mp4Arguments(job), null, cancellationToken);
        if (mp4Exit != 0)
        {
            throw new InvalidOperationException($"ffmpeg failed on the MP4 of a GIF with exit code {mp4Exit}.");
        }

        // The WebM is an extra: without it the readers get the MP4, which every browser plays.
        var (webmExit, _) = await FfmpegVideoTranscoder.RunAsync(options.FfmpegPath, WebmArguments(job), null, cancellationToken);
        if (webmExit != 0)
        {
            File.Delete(Path.Combine(job.OutputDirectory, GifVideoJob.WebmFileName));
        }
    }

    /// <summary>
    /// The scaling of both videos: the longer side to at most <see cref="GifVideoJob.MaxSide"/>, the other one kept in
    /// proportion (<c>-2</c>), both even as <c>yuv420p</c> needs; a transparent pixel becomes black.
    /// </summary>
    public static string ScaleFilter { get; } = string.Create(
        CultureInfo.InvariantCulture,
        $"scale=w='if(gte(iw,ih),trunc(min({GifVideoJob.MaxSide},iw)/2)*2,-2)':h='if(gte(iw,ih),-2,trunc(min({GifVideoJob.MaxSide},ih)/2)*2)':flags=lanczos,format=yuv420p");

    /// <summary>The <c>ffmpeg</c> arguments of the MP4: H.264 main at CRF 25, no sound, the index at the start.</summary>
    public static IReadOnlyList<string> Mp4Arguments(GifVideoJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return
        [
            "-hide_banner", "-nostats", "-loglevel", "error", "-y",
            "-i", job.SourcePath,
            "-map", "0:v:0", "-an",
            "-vf", ScaleFilter,
            "-c:v", "libx264", "-preset", "slow", "-profile:v", "main", "-pix_fmt", "yuv420p", "-crf", "25",
            "-movflags", "+faststart",
            "-f", "mp4",
            Path.Combine(job.OutputDirectory, GifVideoJob.Mp4FileName),
        ];
    }

    /// <summary>The <c>ffmpeg</c> arguments of the WebM: VP9 at constant quality 38, no sound.</summary>
    public static IReadOnlyList<string> WebmArguments(GifVideoJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return
        [
            "-hide_banner", "-nostats", "-loglevel", "error", "-y",
            "-i", job.SourcePath,
            "-map", "0:v:0", "-an",
            "-vf", ScaleFilter,
            "-c:v", "libvpx-vp9", "-b:v", "0", "-crf", "38", "-deadline", "good", "-cpu-used", "4", "-row-mt", "1",
            "-pix_fmt", "yuv420p",
            "-f", "webm",
            Path.Combine(job.OutputDirectory, GifVideoJob.WebmFileName),
        ];
    }
}
