using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Platform.Modules.Media.Videos;

/// <summary>Where the FFmpeg programs are (<c>Media:Video:FfmpegPath</c>, <c>Media:Video:FfprobePath</c>).</summary>
public sealed record FfmpegOptions(string FfmpegPath, string FfprobePath);

/// <summary>
/// <see cref="IVideoTranscoder"/> by FFmpeg run as a process in the workers container (ADR-0135): <c>ffprobe</c> reads
/// the size, the rotation and the duration; <c>ffmpeg</c> makes one H.264/AAC HLS playlist of six-second segments per
/// quality, then the poster from the frame at a tenth of the duration. The arguments come from
/// <see cref="TranscodeArguments"/> and <see cref="PosterArguments"/>, which the tests check; the processes themselves
/// run only on a stand (no FFmpeg in tests or CI).
/// </summary>
public sealed class FfmpegVideoTranscoder(FfmpegOptions options) : IVideoTranscoder
{
    /// <summary>The length of an HLS segment in seconds.</summary>
    public const int SegmentSeconds = 6;

    public async Task<VideoProbe> ProbeAsync(string sourcePath, CancellationToken cancellationToken)
    {
        var (exitCode, output) = await RunAsync(
            options.FfprobePath,
            ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height:stream_side_data=rotation:format=duration",
                "-of", "json", sourcePath],
            null,
            cancellationToken);
        return exitCode == 0 && ParseProbe(output) is { } probe
            ? probe
            : throw new UnreadableVideoException($"ffprobe found no video stream (exit code {exitCode}).");
    }

    public async Task TranscodeAsync(VideoJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(progress);
        var total = job.Probe.Duration.TotalMicroseconds;
        for (var i = 0; i < job.Qualities.Count; i++)
        {
            var done = i;
            var count = job.Qualities.Count;
            var (exitCode, _) = await RunAsync(
                options.FfmpegPath,
                TranscodeArguments(job, job.Qualities[i]),
                line =>
                {
                    // -progress pipe:1 prints out_time_us=<microseconds> as the encoding goes.
                    if (total > 0 && line.StartsWith("out_time_us=", StringComparison.Ordinal)
                        && long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us))
                    {
                        progress.Report((done + Math.Clamp(us / total, 0, 1)) / count);
                    }
                },
                cancellationToken);
            if (exitCode != 0)
            {
                throw new InvalidOperationException($"ffmpeg failed on {job.Qualities[i].Name} with exit code {exitCode}.");
            }
        }

        var (posterExit, _) = await RunAsync(options.FfmpegPath, PosterArguments(job), null, cancellationToken);
        if (posterExit != 0)
        {
            throw new InvalidOperationException($"ffmpeg failed on the poster with exit code {posterExit}.");
        }

        progress.Report(1);
    }

    /// <summary>The <c>ffmpeg</c> arguments of one quality: H.264 main, AAC stereo, VOD HLS, progress on stdout.</summary>
    public static IReadOnlyList<string> TranscodeArguments(VideoJob job, VideoQuality quality)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(quality);
        var kbps = quality.VideoKbps.ToString(CultureInfo.InvariantCulture);
        return
        [
            "-hide_banner", "-nostats", "-loglevel", "error", "-y",
            "-i", job.SourcePath,
            "-map", "0:v:0", "-map", "0:a:0?",
            "-vf", string.Create(CultureInfo.InvariantCulture, $"scale={quality.Width}:{quality.Height}"),
            "-c:v", "libx264", "-preset", "veryfast", "-profile:v", "main", "-pix_fmt", "yuv420p", "-crf", "23",
            "-maxrate", kbps + "k", "-bufsize", (quality.VideoKbps * 2).ToString(CultureInfo.InvariantCulture) + "k",
            "-g", "48", "-keyint_min", "48", "-sc_threshold", "0",
            "-c:a", "aac", "-ac", "2", "-b:a", quality.AudioKbps.ToString(CultureInfo.InvariantCulture) + "k",
            "-f", "hls", "-hls_time", SegmentSeconds.ToString(CultureInfo.InvariantCulture), "-hls_playlist_type", "vod",
            "-hls_segment_filename", Path.Combine(job.OutputDirectory, quality.Name + "_%03d.ts"),
            "-progress", "pipe:1",
            Path.Combine(job.OutputDirectory, quality.Name + ".m3u8"),
        ];
    }

    /// <summary>The <c>ffmpeg</c> arguments of the poster: one JPEG frame at a tenth of the duration, in the largest quality.</summary>
    public static IReadOnlyList<string> PosterArguments(VideoJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var largest = job.Qualities[^1];
        var at = job.Probe.Duration.TotalSeconds / 10;
        return
        [
            "-hide_banner", "-nostats", "-loglevel", "error", "-y",
            "-ss", at.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", job.SourcePath,
            "-frames:v", "1",
            "-vf", string.Create(CultureInfo.InvariantCulture, $"scale={largest.Width}:{largest.Height}"),
            "-q:v", "3",
            Path.Combine(job.OutputDirectory, VideoJob.PosterFileName),
        ];
    }

    /// <summary>
    /// The probe of <c>ffprobe -of json</c>: the size as shown (a rotation of ±90° swaps it) and the duration;
    /// <c>null</c> when the output has no video stream with a size or no duration.
    /// </summary>
    public static VideoProbe? ParseProbe(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
            {
                return null;
            }

            var stream = streams[0];
            if (!stream.TryGetProperty("width", out var w) || !stream.TryGetProperty("height", out var h)
                || !root.TryGetProperty("format", out var format) || !format.TryGetProperty("duration", out var d)
                || !double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            {
                return null;
            }

            var (width, height) = (w.GetInt32(), h.GetInt32());
            var rotation = 0;
            if (stream.TryGetProperty("side_data_list", out var sideData))
            {
                foreach (var item in sideData.EnumerateArray())
                {
                    if (item.TryGetProperty("rotation", out var r) && r.ValueKind == JsonValueKind.Number)
                    {
                        rotation = r.GetInt32();
                    }
                }
            }

            if (Math.Abs(rotation) % 180 == 90)
            {
                (width, height) = (height, width);
            }

            return width > 0 && height > 0 && seconds > 0 ? new VideoProbe(width, height, TimeSpan.FromSeconds(seconds)) : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Runs <paramref name="program"/> with <paramref name="arguments"/>, giving each line of its output to <paramref name="onLine"/>.</summary>
    internal static async Task<(int ExitCode, string Output)> RunAsync(
        string program, IReadOnlyList<string> arguments, Action<string>? onLine, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start.");
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        var output = new System.Text.StringBuilder();
        try
        {
            while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                output.AppendLine(line);
                onLine?.Invoke(line);
            }

            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        await errors;
        return (process.ExitCode, output.ToString());
    }
}
