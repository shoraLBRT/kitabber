using Platform.Modules.Media.Videos;

namespace Platform.Modules.Media.Loops;

/// <summary>
/// The converter of tests and of a machine without FFmpeg (<c>Media:Video:Transcoder=Fake</c>, ADR-0164): it writes a
/// stand-in MP4 and WebM whose sizes are shares of the GIF's, a tenth and a twentieth by default. Tests set the shares,
/// whether it writes the WebM and how many times it fails.
/// </summary>
public sealed class FakeGifToVideo : IGifToVideo
{
    private int _failuresLeft;

    /// <summary>The MP4's size as a share of the GIF's.</summary>
    public double Mp4Share { get; set; } = 0.1;

    /// <summary>The WebM's size as a share of the GIF's.</summary>
    public double WebmShare { get; set; } = 0.05;

    /// <summary>When cleared, no WebM is written.</summary>
    public bool WritesWebm { get; set; } = true;

    /// <summary>When set, every source is unreadable.</summary>
    public bool Unreadable { get; set; }

    /// <summary>How many of the next conversions throw a failure that may pass.</summary>
    public int FailuresLeft
    {
        get => Volatile.Read(ref _failuresLeft);
        set => Volatile.Write(ref _failuresLeft, value);
    }

    /// <summary>How many conversions started.</summary>
    public int Runs { get; private set; }

    public async Task ConvertAsync(GifVideoJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        Runs++;
        if (Unreadable)
        {
            throw new UnreadableVideoException("The fake converter was told the source is unreadable.");
        }

        if (Interlocked.Decrement(ref _failuresLeft) >= 0)
        {
            throw new IOException("The fake converter was told to fail.");
        }

        Interlocked.Exchange(ref _failuresLeft, 0);
        var size = new FileInfo(job.SourcePath).Length;
        await WriteAsync(Path.Combine(job.OutputDirectory, GifVideoJob.Mp4FileName), size, Mp4Share, cancellationToken);
        if (WritesWebm)
        {
            await WriteAsync(Path.Combine(job.OutputDirectory, GifVideoJob.WebmFileName), size, WebmShare, cancellationToken);
        }
    }

    private static Task WriteAsync(string path, long sourceSize, double share, CancellationToken cancellationToken)
    {
        var bytes = new byte[Math.Max(1, (int)Math.Round(sourceSize * share))];
        Array.Fill(bytes, (byte)'v');
        return File.WriteAllBytesAsync(path, bytes, cancellationToken);
    }
}
