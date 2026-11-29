using System.Globalization;
using System.Text;

namespace Platform.Modules.Media.Videos;

/// <summary>
/// The transcoder of tests and of a machine without FFmpeg (<c>Media:Video:Transcoder=Fake</c>, ADR-0135): it reads
/// nothing of the source and writes, for each quality, a one-segment playlist and a stand-in segment, and a stand-in
/// poster, reporting progress as it goes. Tests set what it reports and how many times it fails.
/// </summary>
public sealed class FakeVideoTranscoder : IVideoTranscoder
{
    private int _failuresLeft;

    /// <summary>What every source is probed as; by default a landscape 720p video of ten seconds.</summary>
    public VideoProbe Probe { get; set; } = new(1280, 720, TimeSpan.FromSeconds(10));

    /// <summary>When set, every source is unreadable.</summary>
    public bool Unreadable { get; set; }

    /// <summary>How many of the next transcodings throw a failure that may pass.</summary>
    public int FailuresLeft
    {
        get => Volatile.Read(ref _failuresLeft);
        set => Volatile.Write(ref _failuresLeft, value);
    }

    /// <summary>How many transcodings started.</summary>
    public int Runs { get; private set; }

    public Task<VideoProbe> ProbeAsync(string sourcePath, CancellationToken cancellationToken) =>
        Unreadable ? throw new UnreadableVideoException("The fake transcoder was told the source is unreadable.") : Task.FromResult(Probe);

    public async Task TranscodeAsync(VideoJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(progress);
        Runs++;
        progress.Report(0.25);
        if (Interlocked.Decrement(ref _failuresLeft) >= 0)
        {
            throw new IOException("The fake transcoder was told to fail.");
        }

        Interlocked.Exchange(ref _failuresLeft, 0);
        var seconds = Math.Max(1, (int)Math.Ceiling(job.Probe.Duration.TotalSeconds));
        for (var i = 0; i < job.Qualities.Count; i++)
        {
            var name = job.Qualities[i].Name;
            var playlist = string.Create(
                CultureInfo.InvariantCulture,
                $"#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:{seconds}\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXTINF:{seconds}.0,\n{name}_000.ts\n#EXT-X-ENDLIST\n");
            await File.WriteAllTextAsync(Path.Combine(job.OutputDirectory, name + ".m3u8"), playlist, cancellationToken);
            await File.WriteAllBytesAsync(
                Path.Combine(job.OutputDirectory, name + "_000.ts"), Encoding.ASCII.GetBytes("fake segment " + name), cancellationToken);
            progress.Report(0.25 + (0.7 * (i + 1) / job.Qualities.Count));
        }

        await File.WriteAllBytesAsync(Path.Combine(job.OutputDirectory, VideoJob.PosterFileName), [0xFF, 0xD8, 0xFF, 0xD9], cancellationToken);
        progress.Report(1);
    }
}
